using System.Text.Json;
using Auther.Contracts;
using Auther.Core.Llm;
using Xunit;
using static Auther.Tests.AgentsAndRoutinesTests;

namespace Auther.Tests;

public sealed class VoiceActTests
{
    private const string ToolsJson = """[{"type":"function","function":{"name":"manage_notepad","description":"Open the notepad"}}]""";

    [Fact]
    public void PromptTools_AreInjectedOnlyWhenModelLacksNativeToolCalling()
    {
        var capsNoTools = new ModelCapabilities(SupportsVision: true, SupportsTools: false, SupportsThinking: false);
        var capsWithTools = new ModelCapabilities(SupportsVision: true, SupportsTools: true, SupportsThinking: false);
        var local = new ProviderProfile { Id = "p", Name = "Ollama", Kind = ProviderKind.Ollama, BaseUrl = "http://localhost:11434/v1", ModelId = "qwen2.5vl:7b" };

        Assert.True(UniversalLlmRouter.ShouldInjectPromptTools(local, capsNoTools, ToolsJson));
        Assert.False(UniversalLlmRouter.ShouldInjectPromptTools(local, capsWithTools, ToolsJson));
        Assert.False(UniversalLlmRouter.ShouldInjectPromptTools(local with { CompactPromptMode = true }, capsNoTools, ToolsJson));
        Assert.False(UniversalLlmRouter.ShouldInjectPromptTools(local with { SupportsNativeTools = false }, capsNoTools, ToolsJson));
        Assert.False(UniversalLlmRouter.ShouldInjectPromptTools(local, capsNoTools, null));
        Assert.False(UniversalLlmRouter.ShouldInjectPromptTools(local, capsNoTools, "[]"));
    }

    [Fact]
    public void PromptTools_AppendCallProtocolToExistingSystemMessageWithoutMutatingInput()
    {
        var msgs = new List<ChatMessage> { new("system", "You are Auther."), new("user", "open notepad") };

        var enriched = UniversalLlmRouter.WithPromptToolInstructions(msgs, ToolsJson);

        Assert.Equal(msgs.Count, enriched.Count);
        Assert.Equal("system", enriched[0].Role);
        Assert.Contains("You are Auther.", enriched[0].Content);
        Assert.Contains("<tool_call>", enriched[0].Content);
        Assert.Contains("</tool_call>", enriched[0].Content);
        Assert.Contains("manage_notepad", enriched[0].Content);
        Assert.DoesNotContain("<tool_call>", msgs[0].Content); // original history must not be mutated

        // The injected instruction + the model's emitted block round-trip through the existing fallback parser.
        var call = UniversalLlmRouter.ExtractFallbackToolCalls(
            """<tool_call>{"name":"manage_notepad","arguments":{"action":"open"}}</tool_call>""");
        Assert.Single(call);
        Assert.Equal(CanonicalTools.ManageNotepad, call[0].ToolName);
        Assert.Contains("\"open\"", call[0].ArgumentsJson);
    }

    [Fact]
    public void PromptTools_InsertSystemMessageWhenHistoryHasNone()
    {
        var enriched = UniversalLlmRouter.WithPromptToolInstructions([new ChatMessage("user", "hi")], ToolsJson);
        Assert.Equal("system", enriched[0].Role);
        Assert.Contains("manage_notepad", enriched[0].Content);
        Assert.Equal("user", enriched[1].Role);
    }

    [Fact]
    public void PickBestOllamaModel_PrefersToolCapableModelsOverVisionOnlyQwen25Vl()
    {
        // qwen2.5vl:7b reports completion+vision only (no tools), so a vision-only model must not win
        // over an installed tool-capable model when choosing the default local brain.
        Assert.Equal("qwen3.5:4b", UniversalLlmRouter.PickBestOllamaModel(["qwen2.5vl:7b", "qwen3.5:4b"]));
        Assert.Equal("gemma4:e2b", UniversalLlmRouter.PickBestOllamaModel(["qwen2.5vl:7b", "gemma4:e2b"]));
        // With only a vision-only model installed it is still returned rather than an empty value.
        Assert.Equal("qwen2.5vl:7b", UniversalLlmRouter.PickBestOllamaModel(["qwen2.5vl:7b"]));
    }

    [Theory]
    [InlineData("http://localhost:11434/v1", true)]
    [InlineData("http://127.0.0.1:11434", true)]
    [InlineData("http://192.168.1.50:11434/v1", false)]
    [InlineData("https://api.openai.com/v1", false)]
    [InlineData("not a url", false)]
    public void OllamaServerLauncher_OnlyAutoStartsLoopbackOllamaUrls(string baseUrl, bool expected)
    {
        Assert.Equal(expected, OllamaServerLauncher.IsLoopbackOllamaUrl(baseUrl));
    }

    [Fact]
    public async Task PromptTools_RetryAfterNativeToolsRejected_TeachesTheTextProtocolInstead()
    {
        var handler = new RejectToolsOnceHandler();
        using var router = new UniversalLlmRouter(new InMemorySecretStore(), new HttpClient(handler));
        var profile = new ProviderProfile
        {
            Id = "t", Name = "Test", BaseUrl = "http://127.0.0.1:9/v1", ModelId = "m", SupportsNativeTools = true
        };
        var messages = new[] { new ChatMessage("system", "You are Auther."), new ChatMessage("user", "draw a box") };
        var chunks = new List<LlmStreamChunk>();

        await foreach (var chunk in router.StreamChatAsync(profile, messages, ToolsJson))
            chunks.Add(chunk);

        Assert.Equal(2, handler.Bodies.Count);
        Assert.Contains("\"tools\":", handler.Bodies[0]);
        Assert.DoesNotContain("\"tools\":", handler.Bodies[1]); // native tools were rejected
        // System.Text.Json escapes angle brackets, so inspect the decoded message content.
        using (var retry = JsonDocument.Parse(handler.Bodies[1]))
        {
            var system = retry.RootElement.GetProperty("messages").EnumerateArray()
                .First(m => m.GetProperty("role").GetString() == "system")
                .GetProperty("content").GetString() ?? string.Empty;
            Assert.Contains("<tool_call>", system);
        }
        Assert.Contains(chunks, c => c.DeltaText == "done");
    }

    private sealed class RejectToolsOnceHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal) != true)
                return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            Bodies.Add(body);
            if (Bodies.Count == 1)
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":"this model does not support tools"}""", System.Text.Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("data: {\"choices\":[{\"delta\":{\"content\":\"done\"}}]}\n\ndata: [DONE]\n\n",
                    System.Text.Encoding.UTF8, "text/event-stream")
            };
        }
    }
}
