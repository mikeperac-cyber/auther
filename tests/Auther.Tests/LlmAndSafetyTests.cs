using Auther.Contracts;
using Auther.Core.Llm;
using Auther.Core.Safety;
using Xunit;

namespace Auther.Tests;

public sealed class LlmAndSafetyTests
{
    [Fact]
    public void UniversalLlmRouter_ParsesSseAndResilientFallbackToolCalls()
    {
        var sseJson = """{"choices":[{"delta":{"content":"Hello ","tool_calls":[{"index":0,"id":"c1","function":{"name":"draw_on_screen","arguments":"{\"elements\":[]}"}}]}}]}""";
        Assert.True(UniversalLlmRouter.TryParseSseDelta(sseJson, out var text, out var tools));
        Assert.Equal("Hello ", text);
        Assert.Single(tools);
        Assert.Equal("draw_on_screen", tools[0].Name);

        // Malformed SSE chunk must not throw
        Assert.False(UniversalLlmRouter.TryParseSseDelta("{broken json", out _, out _));

        // Fallback <tool_call> extraction ignores malformed partial blocks and parses valid ones
        var raw = "Sure! <tool_call>{bad json</tool_call> <tool_call>{\"name\":\"show_3d_explainer\",\"arguments\":{\"preset\":\"gpu_pipeline\"}}</tool_call>";
        var extracted = UniversalLlmRouter.ExtractFallbackToolCalls(raw);
        Assert.Single(extracted);
        Assert.Equal("show_3d_explainer", extracted[0].ToolName);
        Assert.Contains("gpu_pipeline", extracted[0].ArgumentsJson);
    }

    [Fact]
    public void UniversalLlmRouter_CompactsLongHistoryAndKeepsOnlyLatestImage()
    {
        var msgs = new List<ChatMessage> { new("system", "sys") };
        for (var i = 0; i < 20; i++)
            msgs.Add(new ChatMessage("user", $"turn {i}", ImageBase64Jpeg: $"img{i}"));

        var compacted = UniversalLlmRouter.CompactMessages(msgs, maxTurnsToKeep: 6);
        Assert.Contains(compacted, m => m.Role == "system" && m.Content.Contains("Compacted"));
        var withImages = compacted.Where(m => m.ImageBase64Jpeg is not null).ToList();
        Assert.Single(withImages);
        Assert.Equal("img19", withImages[0].ImageBase64Jpeg);
    }

    [Fact]
    public void SafetyPolicyEngine_EnforcesModesAndDefaultsUnannotatedMcpToGated()
    {
        var engine = new SafetyPolicyEngine();
        var clickReq = new ToolCallRequest("1", CanonicalTools.ClickUiElement, "{\"x\":500,\"y\":500}");
        var drawReq = new ToolCallRequest("2", CanonicalTools.DrawOnScreen, "{\"elements\":[]}");

        Assert.Equal(SafetyGateOutcome.AllowImmediate, engine.Evaluate(SafetyMode.TutorOnly, drawReq).Outcome);
        Assert.Equal(SafetyGateOutcome.BlockTutorOnly, engine.Evaluate(SafetyMode.TutorOnly, clickReq).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval, engine.Evaluate(SafetyMode.ConfirmEvery, clickReq).Outcome);
        Assert.Equal(SafetyGateOutcome.AllowImmediate, engine.Evaluate(SafetyMode.VoiceAuto, clickReq).Outcome);

        // Unannotated MCP tool must default to gated
        var fakeMcp = new StubMcpManager(
        [
            new McpToolDescriptor("srv", "unannotated_write", "desc", "{}", ReadOnlyHint: null, DestructiveHint: null),
            new McpToolDescriptor("srv", "safe_read", "desc", "{}", ReadOnlyHint: true, DestructiveHint: false)
        ]);
        var unannotatedReq = new ToolCallRequest("3", CanonicalTools.McpCall, "{\"server_id\":\"srv\",\"tool_name\":\"unannotated_write\"}");
        var readOnlyReq = new ToolCallRequest("4", CanonicalTools.McpCall, "{\"server_id\":\"srv\",\"tool_name\":\"safe_read\"}");

        Assert.Equal(SafetyGateOutcome.RequireApproval, engine.Evaluate(SafetyMode.VoiceAuto, unannotatedReq, fakeMcp).Outcome);
        Assert.Equal(SafetyGateOutcome.AllowImmediate, engine.Evaluate(SafetyMode.VoiceAuto, readOnlyReq, fakeMcp).Outcome);

        fakeMcp.SetToolAllowlist("srv", "unannotated_write", true);
        Assert.Equal(SafetyGateOutcome.AllowImmediate, engine.Evaluate(SafetyMode.VoiceAuto, unannotatedReq, fakeMcp).Outcome);
    }

    [Fact]
    public void IntegrationCatalog_ExposesOver100AppsWithSearchAndCategories()
    {
        Assert.True(Auther.Core.Mcp.IntegrationCatalog.All.Count >= 120);
        var github = Auther.Core.Mcp.IntegrationCatalog.Search("github");
        Assert.Contains(github, a => a.Id == "github");
        var google = Auther.Core.Mcp.IntegrationCatalog.Search(null, "Google Workspace");
        Assert.True(google.Count >= 10);

        var spoken = Auther.Core.OneBrain.OneBrainSession.CleanTextForSpeech("**Done!** Check [Docs](https://example.com) and `Auther.App`.");
        Assert.Equal("Done! Check Docs and Auther.App.", spoken);

        var sb = new System.Text.StringBuilder("First sentence is complete. Second part");
        Assert.True(Auther.Core.OneBrain.OneBrainSession.TryPopCompleteSentence(sb, out var first));
        Assert.Equal("First sentence is complete.", first);
        Assert.Equal(" Second part", sb.ToString());
    }

    [Fact]
    public void UniversalLlmRouter_HandlesOllamaCapabilitiesNativeNdjsonAndThinkFilter()
    {
        var qwenVlCaps = UniversalLlmRouter.ParseOllamaShowCapabilities("""{"capabilities":["completion","vision"]}""");
        Assert.True(qwenVlCaps.SupportsVision);
        Assert.False(qwenVlCaps.SupportsTools);
        Assert.False(qwenVlCaps.SupportsThinking);

        var deepseekCaps = UniversalLlmRouter.ParseOllamaShowCapabilities("""{"capabilities":["completion","tools","thinking"]}""");
        Assert.False(deepseekCaps.SupportsVision);
        Assert.True(deepseekCaps.SupportsTools);
        Assert.True(deepseekCaps.SupportsThinking);

        Assert.Equal("qwen3.5:4b", UniversalLlmRouter.PickBestOllamaModel(["qwen2.5vl:7b", "deepseek-r1:8b", "qwen3.5:4b"]));

        var profile = new ProviderProfile { Id = "ollama", Name = "Ollama", Kind = ProviderKind.Ollama, BaseUrl = "http://localhost:11434/v1", ModelId = "qwen3.5:4b" };
        var payload = UniversalLlmRouter.BuildOllamaNativePayload(profile, [new ChatMessage("user", "Hi", "BASE64IMG")], null, includeVision: true, disableThinking: true);
        Assert.Contains("\"think\":false", payload);
        Assert.Contains("\"keep_alive\":\"15m\"", payload);
        Assert.Contains("\"images\":[\"BASE64IMG\"]", payload);

        var ndjson = """{"message":{"role":"assistant","content":"Done!","tool_calls":[{"function":{"name":"draw_on_screen","arguments":{"elements":[]}}}]},"done":false}""";
        Assert.True(UniversalLlmRouter.TryParseOllamaNdjsonLine(ndjson, out var delta, out var calls, out var done));
        Assert.Equal("Done!", delta);
        Assert.Single(calls);
        Assert.Equal("draw_on_screen", calls[0].ToolName);
        Assert.False(done);

        // Streaming <think> filter strips tags cleanly even when split across arbitrary chunk boundaries
        var filter = new StreamingThinkTagFilter();
        var rendered = filter.Push("Hi! <thi") + filter.Push("nk>secret reasoning") + filter.Push(" here</thi") + filter.Push("nk>Ready now.") + filter.Flush();
        Assert.Equal("Hi! Ready now.", rendered);
    }

    private sealed class StubMcpManager(IReadOnlyList<McpToolDescriptor> tools) : IMcpClientManager
    {
        private readonly HashSet<string> _allowed = new(StringComparer.OrdinalIgnoreCase);
        public Task<IReadOnlyList<McpToolDescriptor>> RefreshToolsAsync(CancellationToken ct = default) => Task.FromResult(tools);
        public IReadOnlyList<McpToolDescriptor> GetCachedTools() => tools;
        public bool IsToolAllowlisted(string serverId, string toolName) => _allowed.Contains($"{serverId}:{toolName}");
        public void SetToolAllowlist(string serverId, string toolName, bool allowed)
        {
            if (allowed) _allowed.Add($"{serverId}:{toolName}");
            else _allowed.Remove($"{serverId}:{toolName}");
        }
        public Task<(bool Success, string Output)> InvokeToolAsync(string s, string t, string a, CancellationToken ct = default) =>
            Task.FromResult((true, "ok"));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
