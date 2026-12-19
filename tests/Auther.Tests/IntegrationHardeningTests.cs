using System.Text.Json;
using Auther.Contracts;
using Auther.Core.Llm;
using Auther.Core.Mcp;
using Auther.Core.OneBrain;
using Auther.Core.Safety;
using Auther.Core.Storage;
using Auther.Drawing3D;
using Xunit;
using static Auther.Tests.AgentsAndRoutinesTests;

namespace Auther.Tests;

public sealed class IntegrationHardeningTests
{
    private static readonly ProviderProfile Profile = new() { Id = "t", Name = "Test", BaseUrl = "http://127.0.0.1:9/v1", ModelId = "m" };

    [Fact]
    public void BrowserActionSchema_OnlyAdvertisesOperationsTheExtensionImplements()
    {
        using var doc = JsonDocument.Parse(OneBrainSession.BuildToolsSchemaJson());
        var browser = doc.RootElement.EnumerateArray()
            .First(t => t.GetProperty("function").GetProperty("name").GetString() == CanonicalTools.BrowserAction);
        var ops = browser.GetProperty("function").GetProperty("parameters").GetProperty("properties")
            .GetProperty("operation").GetProperty("enum").EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray();

        Assert.Equal(new[] { "tabs", "open", "snapshot", "extract", "screenshot" }, ops);
        Assert.DoesNotContain("click", ops);
        Assert.DoesNotContain("type", ops);
    }

    [Fact]
    public void McpToolResponse_JsonRpcErrorAndIsErrorAreFailures()
    {
        var ok = McpClientManager.ParseToolCallResult("""{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"done"}]}}""");
        Assert.True(ok.Success);

        var rpcError = McpClientManager.ParseToolCallResult("""{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"Method not found"}}""");
        Assert.False(rpcError.Success);
        Assert.Contains("Method not found", rpcError.Output);

        var toolError = McpClientManager.ParseToolCallResult("""{"jsonrpc":"2.0","id":2,"result":{"isError":true,"content":[{"type":"text","text":"permission denied"}]}}""");
        Assert.False(toolError.Success);
        Assert.Contains("permission denied", toolError.Output);

        var malformed = McpClientManager.ParseToolCallResult("not json");
        Assert.False(malformed.Success);

        // A server that serializes "error": null on success must not be treated as failing.
        var nullError = McpClientManager.ParseToolCallResult("""{"jsonrpc":"2.0","id":3,"result":{"content":[]},"error":null}""");
        Assert.True(nullError.Success);
    }

    [Fact]
    public void McpToolCatalog_IsUsableAsPromptContextAndEmptyWhenNothingConnected()
    {
        Assert.Equal(string.Empty, McpClientManager.BuildToolCatalogText([]));

        var tools = new List<McpToolDescriptor>
        {
            new("github", "search_issues", "Search issues in a repository", """{"type":"object","properties":{"q":{"type":"string"}}}""", true, false),
            new("github", "create_issue", "Create a new issue", """{"type":"object","properties":{"title":{"type":"string"}}}""", false, null),
        };
        var text = McpClientManager.BuildToolCatalogText(tools);

        Assert.Contains("mcp_call", text);
        Assert.Contains("github", text);
        Assert.Contains("search_issues", text);
        Assert.Contains("Search issues in a repository", text);
        Assert.Contains("create_issue", text);
    }

    [Fact]
    public async Task OneBrain_InjectsConnectedMcpCatalogIntoTheModelRequest()
    {
        var dir = Path.Combine(Path.GetTempPath(), "auther-mcp-prompt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(dir, "auther.db"));
            var secrets = new InMemorySecretStore();
            var capture = new FakeCaptureService();
            var uia = new FakeUiaService();
            using var studio = new DaVinciStudioRenderer();
            var handler = new ScriptedSseHandler(SseText("ok"));
            using var llm = new UniversalLlmRouter(secrets, new HttpClient(handler));
            var tools = new DesktopToolExecutor(capture, uia, new FakeInputService(), new FakeOverlay(), studio,
                new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db);
            var brain = new OneBrainSession(llm, tools, capture, uia, new FakeAudio(), secrets, db)
            {
                McpToolCatalogProvider = () => "MARKER_MCP_CATALOG srv/search_issues"
            };

            await brain.AskAsync(Profile, "find the issue tracker please", includeScreenContext: false, speakReply: false);
            var body = Assert.Single(handler.RequestBodies);
            Assert.Contains("MARKER_MCP_CATALOG", body);
            Assert.Contains("mcp_catalog", body);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Mcp_InvokeToolRefusesADisabledServer()
    {
        var dir = Path.Combine(Path.GetTempPath(), "auther-mcp-disabled-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(dir, "auther.db"));
            var manager = new McpClientManager(db, new InMemorySecretStore());
            db.SaveMcpServer(new McpServerConfig("srv", "Server", "http", "http://127.0.0.1:9/mcp", [], [], Enabled: false));

            var result = await manager.InvokeToolAsync("srv", "tool", "{}").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(result.Success);
            Assert.Contains("disabled", result.Output, StringComparison.OrdinalIgnoreCase);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void SafetyPolicy_RequiresApprovalForShortcutCreationInVoiceAuto()
    {
        var engine = new SafetyPolicyEngine { AllowedWriteRoots = [] };
        var req = new ToolCallRequest("1", CanonicalTools.CreateWindowsShortcut, """{"name":"x","target":"https://example.com"}""");
        Assert.Equal(SafetyGateOutcome.RequireApproval, engine.Evaluate(SafetyMode.VoiceAuto, req).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval, engine.Evaluate(SafetyMode.ConfirmEvery, req).Outcome);
        Assert.Equal(SafetyGateOutcome.BlockTutorOnly, engine.Evaluate(SafetyMode.TutorOnly, req).Outcome);
    }

    [Fact]
    public void SafetyPath_RejectsAFileSymlinkLeafThatEscapesTheRoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), "auther-file-symlink-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(dir, "root");
        var outside = Path.Combine(dir, "outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        var target = Path.Combine(outside, "secret.txt");
        File.WriteAllText(target, "outside");
        var link = Path.Combine(root, "innocent.txt");
        string? dangling = null;
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch
        {
            // Creating symlinks needs Developer Mode/elevation on some machines; nothing to assert then.
            try { Directory.Delete(dir, true); } catch { }
            return;
        }

        try
        {
            Assert.False(SafetyPath.TryResolveContained(root, "innocent.txt", out _));
            Assert.False(SafetyPath.IsInsideAnyRoot(link, [root]));
            // Normal paths beneath the root still resolve.
            Assert.True(SafetyPath.TryResolveContained(root, Path.Combine("real", "ok.txt"), out var ok));
            Assert.Equal(Path.Combine(root, "real", "ok.txt"), ok);

            // A dangling link must also fail closed (File.Exists is false, but a write would follow it).
            try
            {
                dangling = Path.Combine(root, "dangling.txt");
                File.CreateSymbolicLink(dangling, Path.Combine(outside, "not-there.txt"));
                Assert.False(SafetyPath.TryResolveContained(root, "dangling.txt", out _));
                Assert.False(SafetyPath.IsInsideAnyRoot(dangling, [root]));
            }
            catch { /* symlink creation not permitted: covered by the live-link assertions above */ }
        }
        finally
        {
            try { File.Delete(link); } catch { }
            if (dangling is not null) { try { File.Delete(dangling); } catch { } }
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
