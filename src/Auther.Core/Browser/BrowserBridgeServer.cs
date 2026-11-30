using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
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
    private readonly int _port;
    private readonly HttpListener _listener = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    private WebSocket? _activeSocket;
    private Task? _acceptLoop;

    /// <summary>Per-launch shared secret required on the WS handshake (?token=). Written to the user profile for Auther.BrowserHost.</summary>
    public string AuthToken { get; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public bool IsExtensionConnected => _activeSocket?.State == WebSocketState.Open;

    public BrowserBridgeServer(int port = DefaultPort)
    {
        _port = port;
    }

    public void Start()
    {
        if (_listener.IsListening) return;
        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/bridge/");
        _listener.Start();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Auther");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "browser-bridge-token.txt"), AuthToken);
        }
        catch { }
    }

    public async Task<string> ExecuteAsync(string operation, string payloadJson, CancellationToken ct = default)
    {
        var ws = _activeSocket;
        if (ws is null || ws.State != WebSocketState.Open)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "Chrome extension is not connected. Load browser-extension/ in Chrome and register Auther.BrowserHost."
            });
        }

        var reqId = Guid.NewGuid().ToString("N")[..10];
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[reqId] = tcs;

        var payloadNode = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson);
        var envelope = JsonSerializer.Serialize(new { id = reqId, operation, payload = payloadNode });
        var bytes = Encoding.UTF8.GetBytes(envelope);
        try
        {
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
        }
        catch (Exception ex)
        {
            _pending.TryRemove(reqId, out _);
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
                if (!ctx.Request.IsWebSocketRequest)
                {
                    ctx.Response.StatusCode = 200;
                    var status = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { connected = IsExtensionConnected }));
                    await ctx.Response.OutputStream.WriteAsync(status, ct);
                    ctx.Response.Close();
                    continue;
                }

                // Require the per-launch token so random local processes can't drive the browser.
                var token = ctx.Request.QueryString["token"];
                if (!string.Equals(token, AuthToken, StringComparison.Ordinal))
                {
                    ctx.Response.StatusCode = 403;
                    ctx.Response.Close();
                    continue;
                }

                var wsCtx = await ctx.AcceptWebSocketAsync(null);
                // A new host connection replaces the old one; close the stale socket so its
                // receive loop exits and in-flight requests fail fast instead of hanging.
                var old = Interlocked.Exchange(ref _activeSocket, wsCtx.WebSocket);
                if (old is not null && old.State == WebSocketState.Open)
                {
                    try { await old.CloseAsync(WebSocketCloseStatus.NormalClosure, "replaced", CancellationToken.None); } catch { }
                }
                _ = Task.Run(() => ReceiveLoopAsync(wsCtx.WebSocket, ct), ct);
            }
            catch { break; }
        }
    }

    private async Task ReceiveLoopAsync(WebSocket ws, CancellationToken ct)
    {
        // Accumulate raw bytes and decode once per complete message — decoding per-fragment
        // corrupts multi-byte UTF-8 characters split across fragment boundaries.
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();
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
                ms.Write(buffer, 0, res.Count);
                if (!res.EndOfMessage) continue;

                var msg = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                ms.SetLength(0);
                try
                {
                    using var doc = JsonDocument.Parse(msg);
                    if (doc.RootElement.TryGetProperty("id", out var idEl) && idEl.GetString() is { } id &&
                        _pending.TryRemove(id, out var tcs))
                    {
                        tcs.TrySetResult(msg);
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
            // Socket dropped: fail every in-flight request so callers don't wait out the 25s timeout.
            if (ReferenceEquals(_activeSocket, ws))
                Interlocked.Exchange(ref _activeSocket, null);
            foreach (var kv in _pending)
            {
                if (_pending.TryRemove(kv.Key, out var tcs))
                    tcs.TrySetException(new InvalidOperationException("Browser extension disconnected."));
            }
            try { ms.SetLength(0); } catch { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        if (_activeSocket is not null)
        {
            try { await _activeSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "shutdown", CancellationToken.None); } catch { }
        }
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop; } catch { }
        }
        _cts.Dispose();
    }
}
