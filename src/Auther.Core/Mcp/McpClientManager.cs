using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Auther.Contracts;
using Auther.Core.Storage;

namespace Auther.Core.Mcp;

/// <summary>
/// Open Model Context Protocol (MCP) client supporting local stdio servers and remote Streamable HTTP/SSE servers,
/// with PKCE loopback OAuth helper and SQLite per-tool safety allowlists.
/// Stdio servers are kept as persistent sessions: initialize handshake is performed once,
/// requests are matched to responses by JSON-RPC id, and stderr is drained continuously.
/// </summary>
public sealed class McpClientManager : IMcpClientManager
{
    private const string ProtocolVersion = "2025-06-18";
    private static readonly TimeSpan RpcTimeout = TimeSpan.FromSeconds(45);
    private const int MaxToolPages = 32; // Guard against a server that keeps returning the same nextCursor

    private readonly AutherDatabase _db;
    private readonly ISecretStore _secrets;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(45) };
    private readonly ConcurrentDictionary<string, StdioSession> _stdioSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _httpSessionIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _handshaken = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _lastErrors = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<McpToolDescriptor> _cachedTools = new();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private int _rpcId;

    public McpClientManager(AutherDatabase db, ISecretStore secrets)
    {
        _db = db;
        _secrets = secrets;
    }

    public IReadOnlyList<McpToolDescriptor> GetCachedTools()
    {
        lock (_gate) return _cachedTools.ToList();
    }

    /// <summary>Error recorded by the last RefreshToolsAsync for a server (null when it succeeded).</summary>
    public string? GetLastError(string serverId) => _lastErrors.TryGetValue(serverId, out var error) ? error : null;

    public bool IsToolAllowlisted(string serverId, string toolName) =>
        _db.IsMcpToolAllowlisted(serverId, toolName);

    public void SetToolAllowlist(string serverId, string toolName, bool allowed) =>
        _db.SetMcpToolAllowlist(serverId, toolName, allowed);

    public async Task<IReadOnlyList<McpToolDescriptor>> RefreshToolsAsync(CancellationToken ct = default)
    {
        // Background startup refresh and Settings connect/disconnect must never race: a stale snapshot
        // finishing later would otherwise restore tools of a server the user just disabled.
        await _refreshGate.WaitAsync(ct);
        try
        {
        var servers = _db.LoadMcpServers().Where(s => s.Enabled).ToList();
        var discovered = new List<McpToolDescriptor>();

        foreach (var server in servers)
        {
            _lastErrors.TryRemove(server.Id, out _);
            try
            {
                // tools/list is paginated: follow nextCursor until the server has no more pages.
                string? cursor = null;
                var pages = 0;
                do
                {
                    var listParams = cursor is null ? "{}" : JsonSerializer.Serialize(new { cursor });
                    var respJson = await SendRpcAsync(server, "tools/list", listParams, ct);
                    if (string.IsNullOrWhiteSpace(respJson))
                    {
                        _lastErrors[server.Id] = "tools/list returned an empty response.";
                        break;
                    }
                    using var doc = JsonDocument.Parse(respJson);
                    if (!doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
                    {
                        _lastErrors[server.Id] = "tools/list returned no result.";
                        break;
                    }
                    if (result.TryGetProperty("tools", out var toolsEl) && toolsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in toolsEl.EnumerateArray())
                        {
                            if (t.ValueKind != JsonValueKind.Object) continue;
                            var name = t.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? string.Empty : string.Empty;
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            var desc = t.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? string.Empty : string.Empty;
                            var schema = t.TryGetProperty("inputSchema", out var sc) ? sc.GetRawText() : "{}";
                            bool? readOnly = null;
                            bool? destructive = null;
                            if (t.TryGetProperty("annotations", out var ann) && ann.ValueKind == JsonValueKind.Object)
                            {
                                if (ann.TryGetProperty("readOnlyHint", out var ro) && ro.ValueKind is JsonValueKind.True or JsonValueKind.False)
                                    readOnly = ro.GetBoolean();
                                if (ann.TryGetProperty("destructiveHint", out var dh) && dh.ValueKind is JsonValueKind.True or JsonValueKind.False)
                                    destructive = dh.GetBoolean();
                            }
                            discovered.Add(new McpToolDescriptor(server.Id, name, desc, schema, readOnly, destructive));
                        }
                    }
                    cursor = result.TryGetProperty("nextCursor", out var nc) && nc.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(nc.GetString())
                        ? nc.GetString()
                        : null;
                } while (cursor is not null && ++pages < MaxToolPages);
            }
            catch (Exception ex)
            {
                // Keep discovering remaining MCP servers, but remember why this one failed so Settings can
                // report it instead of painting "Connected" over a dead endpoint.
                _lastErrors[server.Id] = ex.Message;
            }
        }

        lock (_gate)
        {
            _cachedTools.Clear();
            _cachedTools.AddRange(discovered);
        }
        return discovered;
        }
        finally { _refreshGate.Release(); }
    }

    public async Task<(bool Success, string Output)> InvokeToolAsync(
        string serverId,
        string toolName,
        string argumentsJson,
        CancellationToken ct = default)
    {
        var server = _db.LoadMcpServers().FirstOrDefault(s => string.Equals(s.Id, serverId, StringComparison.OrdinalIgnoreCase));
        if (server is null)
            return (false, $"MCP server '{serverId}' is not configured.");
        if (!server.Enabled)
            return (false, $"MCP server '{serverId}' is disabled.");

        var argsNode = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var paramsJson = JsonSerializer.Serialize(new { name = toolName, arguments = argsNode });
        try
        {
            var respJson = await SendRpcAsync(server, "tools/call", paramsJson, ct);
            if (string.IsNullOrWhiteSpace(respJson))
                return (false, "Empty MCP response.");
            return ParseToolCallResult(respJson);
        }
        catch (Exception ex)
        {
            return (false, $"MCP invocation failed: {ex.Message}");
        }
    }

    /// <summary>Classifies a JSON-RPC tools/call response: JSON-RPC error and result.isError are failures.</summary>
    public static (bool Success, string Output) ParseToolCallResult(string respJson)
    {
        if (string.IsNullOrWhiteSpace(respJson)) return (false, "Empty MCP response.");
        try
        {
            using var doc = JsonDocument.Parse(respJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (false, $"Unexpected MCP response: {respJson}");
            if (root.TryGetProperty("error", out var err) &&
                err.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                var msg = err.ValueKind == JsonValueKind.Object &&
                          err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                    ? m.GetString() ?? "MCP error"
                    : err.GetRawText();
                return (false, $"MCP error: {msg}");
            }
            if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
                return (false, "MCP response had no result.");
            if (result.TryGetProperty("isError", out var isErr) && isErr.ValueKind == JsonValueKind.True)
            {
                var detail = result.TryGetProperty("content", out var content) ? content.GetRawText() : result.GetRawText();
                return (false, $"MCP tool reported an error: {detail}");
            }
            return (true, respJson);
        }
        catch (JsonException)
        {
            return (false, $"Invalid MCP response: {respJson}");
        }
    }

    /// <summary>
    /// Compact, model-readable catalog of connected MCP tools. It is injected as untrusted data so the model
    /// knows exactly which server_id/tool_name pairs and schemas it can invoke with mcp_call.
    /// </summary>
    public static string BuildToolCatalogText(IReadOnlyList<McpToolDescriptor> tools, int maxChars = 3500)
    {
        if (tools.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("Connected MCP tools. Call one with mcp_call: {\"server_id\":\"…\",\"tool_name\":\"…\",\"arguments\":{…}} — use these exact names and schemas:");
        var shown = 0;
        foreach (var t in tools
                     .OrderBy(t => t.ServerId, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(t => t.ToolName, StringComparer.OrdinalIgnoreCase))
        {
            var mode = t.ReadOnlyHint == true && t.DestructiveHint != true ? "read-only" : "may require approval";
            var schema = string.IsNullOrWhiteSpace(t.InputSchemaJson) ? "{}" : t.InputSchemaJson.Trim();
            if (schema.Length > 500) schema = schema[..500] + "…";
            var desc = (t.Description ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
            if (desc.Length > 160) desc = desc[..160] + "…";
            var line = $"- server_id=\"{t.ServerId}\" tool_name=\"{t.ToolName}\" ({mode}): {desc} schema={schema}";
            if (sb.Length + line.Length + 1 > maxChars)
            {
                sb.AppendLine($"… ({tools.Count - shown} more tools omitted)");
                break;
            }
            sb.AppendLine(line);
            shown++;
        }
        return sb.ToString().TrimEnd();
    }

    private async Task<string?> SendRpcAsync(McpServerConfig server, string method, string paramsJson, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _rpcId);
        var rpcPayload = $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"{method}\",\"params\":{paramsJson}}}";

        if (server.Transport.Equals("stdio", StringComparison.OrdinalIgnoreCase))
        {
            var session = await GetOrCreateStdioSessionAsync(server, ct);
            return await session.SendRequestAsync(method, paramsJson, ct);
        }

        await EnsureHttpHandshakeAsync(server, ct);
        try
        {
            return await PostHttpRpcAsync(server, rpcPayload, ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
        {
            // MCP servers expire/rotate sessions (404/401 after restart). Drop the stale
            // handshake state and re-initialize once instead of failing until app restart.
            _handshaken.TryRemove(server.Id, out _);
            _httpSessionIds.TryRemove(server.Id, out _);
            await EnsureHttpHandshakeAsync(server, ct);
            return await PostHttpRpcAsync(server, rpcPayload, ct);
        }
    }

    private void CaptureSessionId(string serverId, HttpResponseMessage resp)
    {
        if (resp.Headers.TryGetValues("Mcp-Session-Id", out var values))
        {
            var sid = values.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(sid))
                _httpSessionIds[serverId] = sid;
        }
    }

    // ---------------- Stdio transport ----------------

    private async Task<StdioSession> GetOrCreateStdioSessionAsync(McpServerConfig server, CancellationToken ct)
    {
        if (_stdioSessions.TryGetValue(server.Id, out var existing))
        {
            if (existing.IsAlive) return existing;
            // Crashed session: tear down its process and pipes before starting the replacement.
            _stdioSessions.TryRemove(server.Id, out _);
            try { await existing.DisposeAsync(); } catch { }
        }

        var session = await StdioSession.StartAsync(server, RpcTimeout, ct);
        // Perform the MCP initialize handshake once per session.
        var initParams = JsonSerializer.Serialize(new
        {
            protocolVersion = ProtocolVersion,
            capabilities = new { },
            clientInfo = new { name = "Auther", version = "2.0.0" }
        });
        try
        {
            await session.SendRequestAsync("initialize", initParams, ct);
            await session.SendNotificationAsync("notifications/initialized");
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
        _stdioSessions[server.Id] = session;
        return session;
    }

    private sealed class StdioSession : IAsyncDisposable
    {
        private readonly Process _proc;
        private readonly ConcurrentDictionary<long, TaskCompletionSource<string>> _pending = new();
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly Task _readLoop;
        private readonly Task _errLoop;
        private readonly TimeSpan _timeout;
        private long _nextId;

        private StdioSession(Process proc, TimeSpan timeout)
        {
            _proc = proc;
            _timeout = timeout;
            _readLoop = Task.Run(ReadLoopAsync);
            _errLoop = Task.Run(DrainStderrAsync);
        }

        public bool IsAlive => !_proc.HasExited;

        public static async Task<StdioSession> StartAsync(McpServerConfig server, TimeSpan timeout, CancellationToken ct)
        {
            var psi = new ProcessStartInfo
            {
                FileName = server.EndpointOrCommand,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            // ArgumentList applies CommandLineToArgvW quoting per argument, trailing backslashes included.
            foreach (var arg in server.Args) psi.ArgumentList.Add(arg);
            foreach (var (k, v) in server.Env) psi.Environment[k] = v;

            var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start stdio MCP server.");
            var session = new StdioSession(proc, timeout);
            // Give the process a moment to fail fast on bad commands.
            await Task.Delay(50, ct).ContinueWith(_ => { });
            if (proc.HasExited)
            {
                await session.DisposeAsync();
                throw new InvalidOperationException($"MCP stdio server exited immediately (code {proc.ExitCode}).");
            }
            return session;
        }

        public async Task<string?> SendRequestAsync(string method, string paramsJson, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _nextId);
            var payload = $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"{method}\",\"params\":{paramsJson}}}";
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            try
            {
                await WriteLineAsync(payload, ct);
                // Distinct tokens let callers tell a caller-initiated cancel (their own token) from the RPC timeout.
                using var timeoutCts = new CancellationTokenSource(_timeout);
                using var cancelReg = ct.Register(() => tcs.TrySetCanceled(ct));
                using var timeoutReg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));
                return await tcs.Task;
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        public async Task SendNotificationAsync(string method)
        {
            var payload = $"{{\"jsonrpc\":\"2.0\",\"method\":\"{method}\"}}";
            try { await WriteLineAsync(payload, CancellationToken.None); }
            catch { }
        }

        private async Task WriteLineAsync(string line, CancellationToken ct)
        {
            await _writeLock.WaitAsync(ct);
            try
            {
                await _proc.StandardInput.WriteLineAsync(line.AsMemory(), ct);
                await _proc.StandardInput.FlushAsync(ct);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                while (!_proc.HasExited)
                {
                    var line = await _proc.StandardOutput.ReadLineAsync();
                    if (line is null) break;
                    if (line.Length == 0) continue;
                    JsonElement root;
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        root = doc.RootElement.Clone();
                    }
                    catch
                    {
                        continue; // Non-JSON stdout noise (logs) — ignore.
                    }
                    if (root.TryGetProperty("id", out var idEl) &&
                        idEl.TryGetInt64(out var id) &&
                        _pending.TryRemove(id, out var tcs))
                    {
                        tcs.TrySetResult(line);
                    }
                    // Notifications (no id) and unmatched responses are ignored.
                }
            }
            catch { }
            finally
            {
                FailAllPending(new InvalidOperationException("MCP stdio server disconnected."));
            }
        }

        private async Task DrainStderrAsync()
        {
            try
            {
                while (await _proc.StandardError.ReadLineAsync() is not null) { }
            }
            catch { }
        }

        private void FailAllPending(Exception ex)
        {
            foreach (var kv in _pending)
            {
                if (_pending.TryRemove(kv.Key, out var tcs))
                    tcs.TrySetException(ex);
            }
        }

        public async ValueTask DisposeAsync()
        {
            FailAllPending(new InvalidOperationException("MCP session disposed."));
            try { if (!_proc.HasExited) _proc.Kill(true); } catch { }
            try { await _proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            _proc.Dispose();
            _writeLock.Dispose();
        }
    }

    // ---------------- Streamable HTTP transport ----------------

    private async Task EnsureHttpHandshakeAsync(McpServerConfig server, CancellationToken ct)
    {
        var key = server.Id;
        if (_handshaken.ContainsKey(key)) return;

        var id = Interlocked.Increment(ref _rpcId);
        var initPayload = $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"initialize\",\"params\":{{\"protocolVersion\":\"{ProtocolVersion}\",\"capabilities\":{{}},\"clientInfo\":{{\"name\":\"Auther\",\"version\":\"2.0.0\"}}}}}}";
        using var req = NewHttpRequest(server, initPayload);
        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        CaptureSessionId(server.Id, resp);
        _handshaken[key] = 1;

        // MCP requires a notifications/initialized POST after a successful initialize.
        var notifyPayload = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}";
        try
        {
            using var nreq = NewHttpRequest(server, notifyPayload);
            using var nresp = await _http.SendAsync(nreq, ct);
        }
        catch { }
    }

    private HttpRequestMessage NewHttpRequest(McpServerConfig server, string jsonPayload)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, server.EndpointOrCommand);
        var token = _secrets.ReadSecret($"mcp:{server.Id}");
        if (!string.IsNullOrWhiteSpace(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (_httpSessionIds.TryGetValue(server.Id, out var sid) && !string.IsNullOrWhiteSpace(sid))
            req.Headers.Add("Mcp-Session-Id", sid);
        req.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
        return req;
    }

    private async Task<string?> PostHttpRpcAsync(McpServerConfig server, string rpcPayload, CancellationToken ct)
    {
        using var req = NewHttpRequest(server, rpcPayload);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        CaptureSessionId(server.Id, resp);
        resp.EnsureSuccessStatusCode();

        var contentType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (contentType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
            return await ReadSseResponseAsync(resp, ct);

        return await resp.Content.ReadAsStringAsync(ct);
    }

    private static async Task<string?> ReadSseResponseAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        var data = new StringBuilder();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                data.Append(line[5..].TrimStart());
                // A complete JSON-RPC message per SSE event; return the first parseable one.
                var candidate = data.ToString();
                try
                {
                    using var doc = JsonDocument.Parse(candidate);
                    if (doc.RootElement.TryGetProperty("id", out _))
                        return candidate;
                }
                catch { }
                data.Append('\n');
            }
            else if (line.Length == 0 && data.Length > 0)
            {
                var candidate = data.ToString().Trim();
                if (candidate.Length > 0)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(candidate);
                        if (doc.RootElement.TryGetProperty("id", out _))
                            return candidate;
                    }
                    catch { }
                }
                data.Clear();
            }
        }
        var tail = data.ToString().Trim();
        return tail.Length > 0 ? tail : null;
    }

    /// <summary>
    /// Listens on a loopback callback port for an MCP OAuth redirect and returns the (code, state) it carries.
    /// The caller must compare the state with the one it sent before exchanging the code.
    /// </summary>
    public static async Task<(string? Code, string? State)> RunLoopbackOAuthCallbackAsync(int port, CancellationToken ct = default)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/callback/");
        listener.Start();
        using var reg = ct.Register(() => listener.Stop());
        var ctx = await listener.GetContextAsync();
        var code = ctx.Request.QueryString["code"];
        var state = ctx.Request.QueryString["state"];
        var html = Encoding.UTF8.GetBytes("<html><body><h3>Auther connected. You may close this tab.</h3></body></html>");
        ctx.Response.ContentType = "text/html";
        ctx.Response.ContentLength64 = html.Length;
        await ctx.Response.OutputStream.WriteAsync(html, ct);
        ctx.Response.Close();
        return (code, state);
    }

    public static (string Verifier, string Challenge) CreatePkcePair()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        var verifier = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        var challenge = Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (verifier, challenge);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _stdioSessions.Values)
        {
            try { await session.DisposeAsync(); } catch { }
        }
        _stdioSessions.Clear();
        _http.Dispose();
    }
}
