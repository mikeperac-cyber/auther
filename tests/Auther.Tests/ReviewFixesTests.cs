using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Auther.Contracts;
using Auther.Core.Browser;
using Auther.Core.Dictation;
using Auther.Core.OneBrain;
using Auther.Core.Safety;
using Auther.Core.Storage;
using Auther.Drawing3D;
using Xunit;

namespace Auther.Tests;

/// <summary>Regression tests for issues found in the deep code review.</summary>
public sealed class ReviewFixesTests
{
    [Fact]
    public void ToolSchema_ExposesEveryCanonicalTool()
    {
        var schemaJson = OneBrainSession.BuildToolsSchemaJson();
        using var doc = JsonDocument.Parse(schemaJson);
        var exposed = doc.RootElement.EnumerateArray()
            .Select(t => t.GetProperty("function").GetProperty("name").GetString())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var canonical = typeof(CanonicalTools)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.NotEmpty(canonical);
        var missing = canonical.Where(c => !exposed.Contains(c)).ToList();
        Assert.True(missing.Count == 0, $"Tools missing from LLM schema: {string.Join(", ", missing)}");
    }

    [Fact]
    public void SafetyPath_RejectsTraversalAndRootedPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "auther-root");
        Assert.True(SafetyPath.TryResolveContained(root, "sub/dir/file.txt", out var ok));
        Assert.EndsWith("file.txt", ok);
        Assert.False(SafetyPath.TryResolveContained(root, "../escape.txt", out _));
        Assert.False(SafetyPath.TryResolveContained(root, "a/../../escape.txt", out _));
        Assert.False(SafetyPath.TryResolveContained(root, "C:\\Windows\\evil.dll", out _));
        Assert.False(SafetyPath.TryResolveContained(root, "/etc/passwd", out _));
        Assert.False(SafetyPath.TryResolveContained(root, "", out _));
        Assert.False(SafetyPath.TryResolveContained(root, ".", out _));
    }

    [Fact]
    public async Task CreateFiles_RejectsTraversalButWritesContainedFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-files-{Guid.NewGuid():N}");
        var dbPath = Path.Combine(tempDir, "auther.db");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(dbPath);
            using var studio = new DaVinciStudioRenderer();
            var tools = new DesktopToolExecutor(
                new FakeCapture(), new FakeUia(), new FakeInput(), new FakeOverlay(),
                studio, new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db);

            var projectDir = Path.Combine(tempDir, "proj");
            var evil = await tools.ExecuteAsync(new ToolCallRequest(
                "t1", CanonicalTools.CreateFilesOrCode,
                JsonSerializer.Serialize(new
                {
                    project_dir = projectDir,
                    files = new[]
                    {
                        new { path = "../escape.txt", content = "pwned" },
                        new { path = "src/ok.txt", content = "hello" }
                    }
                })), SafetyMode.VoiceAuto);

            Assert.False(evil.Success);
            Assert.Contains("escapes project_dir", evil.Output);
            Assert.False(File.Exists(Path.Combine(tempDir, "escape.txt")));

            var good = await tools.ExecuteAsync(new ToolCallRequest(
                "t2", CanonicalTools.CreateFilesOrCode,
                JsonSerializer.Serialize(new
                {
                    project_dir = projectDir,
                    files = new[] { new { path = "src/ok.txt", content = "hello" } }
                })), SafetyMode.VoiceAuto);
            Assert.True(good.Success);
            Assert.Equal("hello", File.ReadAllText(Path.Combine(projectDir, "src", "ok.txt")));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void BrowserSafety_DefaultDeniesUnknownOpsAndGatesNonHttpOpen()
    {
        var engine = new SafetyPolicyEngine();
        ToolCallRequest Req(string op, string? url = null)
        {
            var payload = url is null ? (object)new { } : new { url };
            return new("b", CanonicalTools.BrowserAction,
                JsonSerializer.Serialize(new { operation = op, payload }));
        }

        Assert.Equal(SafetyGateOutcome.AllowImmediate,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("snapshot")).Outcome);
        Assert.Equal(SafetyGateOutcome.AllowImmediate,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("open", "https://example.com")).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("open", "file:///C:/Windows/system.ini")).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("open")).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("evaluate")).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("click")).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval,
            engine.Evaluate(SafetyMode.ConfirmEvery, Req("snapshot")).Outcome);
    }

    [Fact]
    public void DictationCorrection_ExtractsEditedSpanNotWholeDocument()
    {
        // User dictated at end of field, then fixed one word inside the inserted text.
        // The learned pair must come from the inserted span — not the whole document.
        var before = "Meeting notes: ";
        var after = "Meeting notes: the quick red fox jumps";
        var inserted = "the quick brown fox jumps";
        var region = DictationController.ExtractEditedRegion(before, after, inserted);
        Assert.Equal("the quick red fox jumps", region);
        var learned = DictationCorrectionDetector.DetectCorrection(inserted, region!);
        Assert.NotNull(learned);
        Assert.Equal("brown", learned.Value.Misheard);
        Assert.Equal("red", learned.Value.Corrected);

        // No pre-insert snapshot: token-anchored fallback still isolates middle corrections.
        var fallback = DictationController.ExtractEditedRegion(
            null, "prefix text the quick red fox jumps suffix", inserted);
        Assert.Equal("the quick red fox jumps", fallback);

        // Unchanged insertion yields no learnable correction.
        var same = DictationController.ExtractEditedRegion(before, before + inserted, inserted);
        Assert.Null(DictationCorrectionDetector.DetectCorrection(inserted, same!));
    }

    [Fact]
    public void PendingApprovals_ExpireAfterTtlAndFailTheirJobs()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"auther-appr-{Guid.NewGuid():N}.db");
        try
        {
            using var db = new AutherDatabase(dbPath);
            var stale = new ApprovalRequest(
                "old-1", CanonicalTools.ClickUiElement, "old approval", "{}",
                JobId: "job-x", CreatedAt: DateTimeOffset.UtcNow.AddHours(-2));
            db.SavePendingApproval(stale);
            db.SaveJob(new AgentJobSnapshot(
                "job-x", "t", "g", AgentJobStatus.WaitingForApproval, "ws",
                [], null, [], [], "old-1",
                DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-2)));

            var fresh = new ApprovalRequest(
                "new-1", CanonicalTools.ClickUiElement, "fresh approval", "{}",
                CreatedAt: DateTimeOffset.UtcNow);
            db.SavePendingApproval(fresh);

            var pending = db.LoadPendingApprovals();
            Assert.DoesNotContain(pending, a => a.Id == "old-1");
            Assert.Contains(pending, a => a.Id == "new-1");

            var job = db.LoadJobs().Single(j => j.JobId == "job-x");
            Assert.Equal(AgentJobStatus.Failed, job.Status);
            Assert.Contains("expired", job.Summary);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    private static int GetFreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task BrowserBridgeServer_ReassemblesFragmentedUtf8Messages()
    {
        var port = GetFreePort();
        await using var server = new BrowserBridgeServer(port);
        server.Start();

        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/bridge/?token={server.AuthToken}"), CancellationToken.None);
        await WaitForConnectionAsync(server);

        // Issue a request; the fake extension receives it on the socket.
        var execTask = server.ExecuteAsync("tabs", "{}");

        var buf = new byte[64 * 1024];
        var res = await ws.ReceiveAsync(buf, CancellationToken.None);
        Assert.Equal(WebSocketMessageType.Text, res.MessageType);
        var requestJson = Encoding.UTF8.GetString(buf, 0, res.Count);
        using var reqDoc = JsonDocument.Parse(requestJson);
        var reqId = reqDoc.RootElement.GetProperty("id").GetString()!;

        // Reply with a multi-byte payload split mid-character across two fragments.
        var payload = "{\"id\":\"" + reqId + "\",\"ok\":true,\"note\":\"héllo wörld → done\"}";
        var bytes = Encoding.UTF8.GetBytes(payload);
        var arrowIndex = payload.IndexOf('→');
        var arrowByteOffset = Encoding.UTF8.GetByteCount(payload[..arrowIndex]);
        var splitAt = arrowByteOffset + 1; // lands inside the 3-byte '→'

        await ws.SendAsync(bytes.AsMemory(0, splitAt), WebSocketMessageType.Text, false, CancellationToken.None);
        await ws.SendAsync(bytes.AsMemory(splitAt), WebSocketMessageType.Text, true, CancellationToken.None);

        var result = await execTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("héllo wörld → done", result);
        Assert.True(server.IsExtensionConnected);
    }

    [Fact]
    public async Task BrowserBridgeServer_FailsPendingRequestsOnDisconnect()
    {
        var port = GetFreePort();
        await using var server = new BrowserBridgeServer(port);
        server.Start();

        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/bridge/?token={server.AuthToken}"), CancellationToken.None);
        await WaitForConnectionAsync(server);

        var execTask = server.ExecuteAsync("tabs", "{}");
        // Drain the request so the pending entry exists.
        var buf = new byte[64 * 1024];
        await ws.ReceiveAsync(buf, CancellationToken.None);

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        var result = await execTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("disconnected", result, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task WaitForConnectionAsync(BrowserBridgeServer server)
    {
        for (var i = 0; i < 100 && !server.IsExtensionConnected; i++)
            await Task.Delay(20);
        Assert.True(server.IsExtensionConnected, "Timed out waiting for bridge socket acceptance.");
    }

    // Minimal fakes (mirroring AgentsAndRoutinesTests patterns).
    private sealed class FakeCapture : IScreenCaptureService
    {
        private static readonly DisplayInfo Primary = new("PRIMARY", 0, 0, 1920, 1080, 1.0, true);
        public DisplayInfo GetPrimaryDisplay() => Primary;
        public IReadOnlyList<DisplayInfo> GetDisplays() => [Primary];
        public Task<(string, int, int, DisplayInfo)> CaptureScreenAsync(int maxEdgePx = 1280, CancellationToken ct = default) =>
            Task.FromResult(("", 1280, 720, Primary));
    }

    private sealed class FakeUia : IUiaService
    {
        public ForegroundSignature GetForegroundSignature() => new(nint.Zero, "Test", "test", "");
        public IReadOnlyList<UiaElementInfo> GetInteractiveControls(DisplayInfo d, int max = 40) => [];
        public string? ReadFocusedTextValue() => null;
    }

    private sealed class FakeInput : IInputService
    {
        public NormalizedPoint GetCursorNormalized(DisplayInfo d) => new(500, 500);
        public void ClickAt(NormalizedPoint n, DisplayInfo d, string b = "left") { }
        public void DragAndDrop(NormalizedPoint f, NormalizedPoint t, DisplayInfo d) { }
        public void TypeText(string t) { }
        public void SendHotkeys(IReadOnlyList<string> k) { }
        public void Scroll(DisplayInfo d, NormalizedPoint? h, string dir, int n) { }
        public bool OpenOrFocusApp(string a, IReadOnlyList<string>? args = null) => true;
        public bool SwitchWindow(string m, string? t = null) => true;
    }

    private sealed class FakeOverlay : IOverlayCanvas
    {
        public void ShowElements(IReadOnlyList<DrawElement> e, string? c = null) { }
        public void AppendElements(IReadOnlyList<DrawElement> e, string? c = null) { }
        public void Clear() { }
        public void FlashClickTarget(NormalizedPoint p, string b = "left") { }
        public void SetInteractiveRects(IReadOnlyList<PixelRect> r) { }
        public void SetLiveCaption(string? c) { }
        public void ApplyScrollDelta(ScreenScrollDelta d) { }
        public void Dispose() { }
    }

    private sealed class FakeMcp : IMcpClientManager
    {
        public Task<IReadOnlyList<McpToolDescriptor>> RefreshToolsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<McpToolDescriptor>>([]);
        public IReadOnlyList<McpToolDescriptor> GetCachedTools() => [];
        public bool IsToolAllowlisted(string s, string t) => false;
        public void SetToolAllowlist(string s, string t, bool a) { }
        public Task<(bool, string)> InvokeToolAsync(string s, string t, string a, CancellationToken ct = default) => Task.FromResult((true, "ok"));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeBrowser : IBrowserBridge
    {
        public bool IsExtensionConnected => false;
        public Task<string> ExecuteAsync(string op, string payload, CancellationToken ct = default) => Task.FromResult("{}");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
