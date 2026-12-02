using System.Net;
using System.Text.Json;
using Auther.Contracts;
using Auther.Core.Llm;
using Auther.Core.OneBrain;
using Xunit;

namespace Auther.Tests;

public sealed class TeachModeAndWarmupTests
{
    [Theory]
    [InlineData("explain how transformers work", true)]
    [InlineData("teach me recursion", true)]
    [InlineData("how do i tie a tie", true)]
    [InlineData("what's the difference between tcp and udp", true)]
    [InlineData("walk me through setting up ollama", true)]
    [InlineData("what is the capital of france", false)]
    [InlineData("click the save button", false)]
    [InlineData("set a reminder for 5pm", false)]
    [InlineData("open notepad", false)]
    public void PromptIsTeachRequest_ClassifiesExplainVersusActionPrompts(string prompt, bool expected)
    {
        Assert.Equal(expected, OneBrainSession.PromptIsTeachRequest(prompt.ToLowerInvariant()));
    }

    [Fact]
    public async Task WarmupOllamaModelAsync_PostsMinimalGenerateWithKeepAlive()
    {
        var handler = new StubHandler();
        using var http = new HttpClient(handler);
        using var router = new UniversalLlmRouter(new InMemorySecretStore(), http);

        var ok = await router.WarmupOllamaModelAsync("http://localhost:11434/v1", "qwen2.5vl:7b");

        Assert.True(ok);
        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("http://localhost:11434/api/generate", handler.LastRequest.RequestUri!.ToString());

        using var doc = JsonDocument.Parse(handler.LastBody!);
        var root = doc.RootElement;
        Assert.Equal("qwen2.5vl:7b", root.GetProperty("model").GetString());
        Assert.Equal("6m", root.GetProperty("keep_alive").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal(1, root.GetProperty("options").GetProperty("num_predict").GetInt32());
    }

    [Fact]
    public async Task WarmupOllamaModelAsync_ReturnsFalseOnServerError()
    {
        var handler = new StubHandler { StatusCode = HttpStatusCode.InternalServerError };
        using var http = new HttpClient(handler);
        using var router = new UniversalLlmRouter(new InMemorySecretStore(), http);

        var ok = await router.WarmupOllamaModelAsync("http://localhost:11434", "qwen2.5vl:7b");

        Assert.False(ok);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest;
        public string? LastBody;
        public HttpStatusCode StatusCode = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(StatusCode) { Content = new StringContent("{}") };
        }
    }

    private sealed class InMemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _map = new();
        public void SaveSecret(string k, string v) => _map[k] = v;
        public string? ReadSecret(string k) => _map.TryGetValue(k, out var v) ? v : null;
        public void DeleteSecret(string k) => _map.Remove(k);
    }
}
