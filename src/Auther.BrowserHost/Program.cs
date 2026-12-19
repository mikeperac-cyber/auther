using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Auther.BrowserHost;

/// <summary>
/// Chrome Native Messaging Host executable bridging Chrome MV3 extension (stdin/stdout length-prefixed JSON)
/// with Auther.Core's loopback WebSocket bridge (ws://127.0.0.1:47821/bridge/).
/// Run with `--register <extension-id>` to register in HKCU Chrome NativeMessagingHosts.
/// </summary>
public static class Program
{
    private const string HostName = "com.auther.browser_host";
    private const string BridgeUrl = "ws://127.0.0.1:47821/bridge/";
    /// <summary>Chrome caps a single host-to-extension message at 1 MB and kills the port beyond that.</summary>
    private const int MaxNativeMessageBytes = 1_000_000;
    private const string ResponseTooLargeJson = "{\"ok\":false,\"error\":\"response too large\"}";

    private static string ResolveBridgeUrl()
    {
        try
        {
            var tokenPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Auther", "browser-bridge-token.txt");
            var token = File.ReadAllText(tokenPath).Trim();
            if (token.Length > 0) return $"{BridgeUrl}?token={Uri.EscapeDataString(token)}";
        }
        catch { }
        return BridgeUrl;
    }

    public static async Task<int> Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "--register")
        {
            var extId = args.Length >= 2 ? args[1] : "nleighncpbnlbmlmjdoapabfmanflbed";
            RegisterNativeHost(extId);
            Console.WriteLine($"Registered {HostName} for extension {extId}.");
            return 0;
        }

        using var ws = new ClientWebSocket();
        try
        {
            // The bridge is loopback-only: if it does not complete the handshake promptly, it is not serving us.
            using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await ws.ConnectAsync(new Uri(ResolveBridgeUrl()), connectCts.Token);
        }
        catch
        {
            WriteNativeMessage(JsonSerializer.Serialize(new { ok = false, error = "Auther desktop app is not running." }));
            return 1;
        }

        using var cts = new CancellationTokenSource();
        var stdinToWs = Task.Run(() => PumpStdinToWebSocketAsync(ws, cts.Token));
        var wsToStdout = Task.Run(() => PumpWebSocketToStdoutAsync(ws, cts.Token));
        await Task.WhenAny(stdinToWs, wsToStdout);
        cts.Cancel();
        return 0;
    }

    private static async Task PumpStdinToWebSocketAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var stdin = Console.OpenStandardInput();
        var lenBuf = new byte[4];
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            if (await ReadExactAsync(stdin, lenBuf, ct) < 4) break;
            var len = BitConverter.ToInt32(lenBuf, 0);
            if (len <= 0 || len > 16 * 1024 * 1024) break;
            var payload = new byte[len];
            if (await ReadExactAsync(stdin, payload, ct) < len) break;
            await ws.SendAsync(payload, WebSocketMessageType.Text, true, ct);
        }
    }

    private static async Task PumpWebSocketToStdoutAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        // Accumulate raw bytes and decode once per complete message — decoding per-fragment
        // corrupts multi-byte UTF-8 characters split across fragment boundaries.
        using var ms = new MemoryStream();
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            var res = await ws.ReceiveAsync(buf, ct);
            if (res.MessageType == WebSocketMessageType.Close)
            {
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
                break;
            }
            ms.Write(buf, 0, res.Count);
            if (!res.EndOfMessage) continue;
            WriteNativeMessage(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
            ms.SetLength(0);
        }
    }

    private static async Task<int> ReadExactAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await s.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (n == 0) return total;
            total += n;
        }
        return total;
    }

    private static void WriteNativeMessage(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length > MaxNativeMessageBytes)
        {
            // Chrome drops the port when a host message exceeds 1 MB; answer with a small error frame
            // (same request id when known) so the caller fails fast instead of waiting out its timeout.
            bytes = Encoding.UTF8.GetBytes(TooLargeReply(json));
        }
        var stdout = Console.OpenStandardOutput();
        stdout.Write(BitConverter.GetBytes(bytes.Length));
        stdout.Write(bytes);
        stdout.Flush();
    }

    private static string TooLargeReply(string oversizedJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(oversizedJson);
            if (doc.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                return JsonSerializer.Serialize(new { id = id.GetString(), ok = false, error = "response too large" });
        }
        catch (JsonException) { }
        return ResponseTooLargeJson;
    }

    private static void RegisterNativeHost(string extensionId)
    {
        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Auther.BrowserHost.exe");
        var manifestDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Auther");
        Directory.CreateDirectory(manifestDir);
        var manifestPath = Path.Combine(manifestDir, $"{HostName}.json");

        var manifest = JsonSerializer.Serialize(new
        {
            name = HostName,
            description = "Auther Native Messaging Host for signed-in Chrome automation",
            path = exePath,
            type = "stdio",
            allowed_origins = new[] { $"chrome-extension://{extensionId}/" }
        }, new JsonSerializerOptions { WriteIndented = true });

        File.WriteAllText(manifestPath, manifest);
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Google\Chrome\NativeMessagingHosts\{HostName}");
        key.SetValue(null, manifestPath);
    }
}
