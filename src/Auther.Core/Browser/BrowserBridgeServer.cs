using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Auther.Contracts;

namespace Auther.Core.Browser;

/// <summary>
/// Loopback WebSocket bridge (127.0.0.1:47821) connecting Auther.Core to Auther.BrowserHost.exe
/// and the signed-in Chrome MV3 extension (task tab groups, ref snapshots, batching, proof screenshots).
/// </summary>
public sealed class BrowserBridgeServer : IBrowserBridge
{
    public const int DefaultPort = 47821;
    /// <summary>Upper bound for one inbound frame; anything larger is discarded instead of buffered.</summary>
    private const int MaxInboundMessageBytes = 16 * 1024 * 1024;
    /// <summary>How long a replaced socket may hold up the accept loop while it is being closed.</summary>
    private static readonly TimeSpan StaleSocketCloseTimeout = TimeSpan.FromSeconds(2);
    private const string NotConnectedError =
        "Chrome extension is not connected. Load browser-extension/ in Chrome and register Auther.BrowserHost.";

    private readonly int _port;
    private readonly HttpListener _listener = new();
    private readonly ConcurrentDictionary<string, PendingRequest> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    /// <summary>The single socket is shared by the voice loop and the job runner; WebSocket allows one outstanding send.</summary>
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly string _tokenPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Auther", "browser-bridge-token.txt");
    private readonly byte[] _tokenBytes;
    private WebSocket? _activeSocket;
    /// <summary>Receive loop of <see cref="_activeSocket"/>; disposal waits for it so the socket is never closed behind a live receive.</summary>
    private Task? _receiveLoop;
    private Task? _acceptLoop;
    private int _stopped;

    /// <summary>Per-launch shared secret required on every request (WS handshake ?token= and the status probe). Written to the user profile for Auther.BrowserHost.</summary>
    public string AuthToken { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public bool IsExtensionConnected => _activeSocket?.State == WebSocketState.Open;

    public BrowserBridgeServer(int port = DefaultPort)
    {
        _port = port;
        _tokenBytes = Encoding.UTF8.GetBytes(AuthToken);
    }

    /// <summary>A request in flight together with the socket it was sent on.</summary>
    private sealed record PendingRequest(TaskCompletionSource<string> Completion, WebSocket Socket);

    public void Start()
    {
        if (_listener.IsListening) return;
        if (Volatile.Read(ref _stopped) != 0)
            throw new InvalidOperationException("The browser bridge has been stopped; create a new BrowserBridgeServer to restart it.");
        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/bridge/");
        try
        {
            _listener.Start();
        }
        catch
        {
            // A failed start must not leave this launch's token file behind for Auther.BrowserHost to pick up.
            DeleteTokenFile();
            throw;
        }
        WriteTokenFile();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    /// <summary>Cancels the accept loop, stops the listener and removes the token file. Idempotent, and safe when never started.</summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        // Stop abandons the request queue but a GetContextAsync issued in the same instant may never
        // observe it; Close also releases the listener so pending accepts fail fast.
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        DeleteTokenFile();
    }

    private void WriteTokenFile()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_tokenPath)!);
            // Write-then-move so a failed write never leaves a truncated token for the host to read.
            var tempPath = _tokenPath + ".tmp";
            File.WriteAllText(tempPath, AuthToken);
            File.Move(tempPath, _tokenPath, overwrite: true);
        }
        catch
        {
            // Without a readable token file Auther.BrowserHost cannot authenticate; the listener itself still works.
            DeleteTokenFile();
        }
    }

    /// <summary>Removes the plaintext token file, but only while it still holds this instance's token (a newer server may own it).</summary>
    private void DeleteTokenFile()
    {
        try
        {
            if (File.Exists(_tokenPath) && TokenMatches(File.ReadAllText(_tokenPath).Trim()))
                File.Delete(_tokenPath);
        }
        catch { }
    }

    /// <summary>Constant-time comparison of the presented token against this launch's secret.</summary>
    private bool TokenMatches(string? presented)
    {
        if (string.IsNullOrEmpty(presented)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), _tokenBytes);
    }

    public async Task<string> ExecuteAsync(string operation, string payloadJson, CancellationToken ct = default)
    {
        var ws = _activeSocket;
        if (ws is null || ws.State != WebSocketState.Open)
            return JsonSerializer.Serialize(new { ok = false, error = NotConnectedError });

        var reqId = Guid.NewGuid().ToString("N")[..10];
        string envelope;
        try
        {
            var payloadNode = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson);
            envelope = JsonSerializer.Serialize(new { id = reqId, operation, payload = payloadNode });
        }
        catch (JsonException ex)
        {
            // Bad caller payload: answer at once instead of leaving a pending entry nobody would complete.
            return JsonSerializer.Serialize(new { ok = false, error = $"Browser bridge request payload is not valid JSON: {ex.Message}" });
        }
        var bytes = Encoding.UTF8.GetBytes(envelope);
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            // The entry goes in only once the payload parsed, and always inside the try that removes it.
            _pending[reqId] = new PendingRequest(tcs, ws);
            try
            {
                await _sendGate.WaitAsync(ct);
                try
                {
                    // The socket may have been replaced while this caller queued behind another send.
                    if (!ReferenceEquals(_activeSocket, ws) || ws.State != WebSocketState.Open)
                        return JsonSerializer.Serialize(new { ok = false, error = "Chrome extension is not connected." });
                    await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
                }
                finally
                {
                    try { _sendGate.Release(); } catch (ObjectDisposedException) { }
                }
            }
            catch (Exception ex)
            {
                return JsonSerializer.Serialize(new { ok = false, error = $"Browser bridge send failed: {ex.Message}" });
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));
            using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled());

            try
            {
            return await tcs.Task;
            }
            catch (OperationCanceledException)
            {
                return JsonSerializer.Serialize(new { ok = false, error = "Browser bridge request timed out." });
            }
            catch (Exception ex)
            {
                return JsonSerializer.Serialize(new { ok = false, error = $"Browser bridge error: {ex.Message}" });
            }
        }
        finally
        {
            _pending.TryRemove(reqId, out _);
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            try
            {
                var ctx = await _listener.GetContextAsync();

                // Every request — the WebSocket handshake and the plain status probe alike — must carry the
                // per-launch token, so no local process or web page can detect or drive the bridge.
                if (!TokenMatches(ctx.Request.QueryString["token"]))
                {
                    ctx.Response.StatusCode = 403;
                    ctx.Response.Close();
                    continue;
                }

                if (!ctx.Request.IsWebSocketRequest)
                {
                    ctx.Response.StatusCode = 200;
                    var status = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { connected = IsExtensionConnected }));
                    await ctx.Response.OutputStream.WriteAsync(status, ct);
                    ctx.Response.Close();
                    continue;
                }

                var wsCtx = await ctx.AcceptWebSocketAsync(null);
                var ws = wsCtx.WebSocket;
                // A new host connection replaces the old one. The new receive loop starts first; only then is
                // the stale socket retired, with a bound, so a slow peer can never stall the accept loop.
                var old = Interlocked.Exchange(ref _activeSocket, ws);
                _receiveLoop = Task.Run(() => ReceiveLoopAsync(ws, ct), ct);
                if (old is not null && !ReferenceEquals(old, ws))
                {
                    // Abort rather than close: the stale socket still has a receive loop, and a close
                    // handshake racing that loop can deadlock. The host reconnects immediately anyway.
                    try { old.Dispose(); } catch { }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested || !_listener.IsListening) break;
                // One bad client (aborted handshake, malformed request) must not take the bridge down for
                // everyone: log it and keep accepting. The pause avoids a hot loop on a persistent fault.
                Debug.WriteLine($"BrowserBridge accept loop: {ex.GetType().Name}: {ex.Message}");
                try { await Task.Delay(200, ct); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task ReceiveLoopAsync(WebSocket ws, CancellationToken ct)
    {
        // Accumulate raw bytes and decode once per complete message — decoding per-fragment
        // corrupts multi-byte UTF-8 characters split across fragment boundaries.
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();
        var discarding = false;
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var res = await ws.ReceiveAsync(buffer, ct);
                if (res.MessageType == WebSocketMessageType.Close)
                {
                    // Complete the close handshake so peers' CloseAsync doesn't hang.
                    try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
                    break;
                }

                if (discarding)
                {
                    // Skipping the remainder of an oversized frame.
                    if (res.EndOfMessage) discarding = false;
                    continue;
                }
                if (ms.Length + res.Count > MaxInboundMessageBytes)
                {
                    // Never buffer an unbounded frame: drop this message entirely.
                    ms.SetLength(0);
                    discarding = !res.EndOfMessage;
                    continue;
                }

                ms.Write(buffer, 0, res.Count);
                if (!res.EndOfMessage) continue;

                // ToArray(): GetBuffer() throws on a MemoryStream that was not created publicly visible.
                var msg = Encoding.UTF8.GetString(ms.ToArray());
                ms.SetLength(0);
                try
                {
                    using var doc = JsonDocument.Parse(msg);
                    if (doc.RootElement.TryGetProperty("id", out var idEl) && idEl.GetString() is { } id &&
                        _pending.TryRemove(id, out var pending))
                    {
                        pending.Completion.TrySetResult(msg);
                    }
                }
                catch (JsonException)
                {
                    // Malformed frame: skip it rather than killing the whole receive loop.
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            // This socket is gone: fail only the requests that were sent on it, so a reconnect (new socket,
            // new receive loop) never kills the requests in flight on its replacement.
            if (ReferenceEquals(_activeSocket, ws))
                Interlocked.Exchange(ref _activeSocket, null);
            foreach (var kv in _pending)
            {
                if (ReferenceEquals(kv.Value.Socket, ws) && _pending.TryRemove(kv.Key, out var pending))
                    pending.Completion.TrySetException(new InvalidOperationException("Browser extension disconnected."));
            }
            try { ws.Dispose(); } catch { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Cancelling stops the receive loop, which disposes its socket. Never call CloseAsync on a
        // socket with a live receive loop: the two close handshakes race and can deadlock.
        Stop();
        var loop = _receiveLoop;
        if (loop is not null)
        {
            try { await Task.WhenAny(loop, Task.Delay(StaleSocketCloseTimeout)); } catch { }
        }
        var socket = Interlocked.Exchange(ref _activeSocket, null);
        if (socket is not null)
        {
            try { socket.Dispose(); } catch { }
        }
        if (_acceptLoop is not null)
        {
            // Bounded: the accept loop exits on Stop(), but shutdown must never depend on it.
            try { await Task.WhenAny(_acceptLoop, Task.Delay(StaleSocketCloseTimeout)); } catch { }
        }
        _cts.Dispose();
        _sendGate.Dispose();
    }
}
