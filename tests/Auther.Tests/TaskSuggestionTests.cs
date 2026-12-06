using System.Text.Json;
using Auther.Agents;
using Auther.Contracts;
using Auther.Core.Llm;
using Auther.Core.OneBrain;
using Auther.Core.Safety;
using Auther.Core.Storage;
using Auther.Drawing3D;
using Xunit;
using static Auther.Tests.AgentsAndRoutinesTests;

namespace Auther.Tests;

public sealed class TaskSuggestionTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"auther-suggest-{Guid.NewGuid():N}.db");
    private readonly AutherDatabase _db;
    private static readonly ProviderProfile Profile = new() { Id = "t", Name = "Test", BaseUrl = "http://127.0.0.1:9/v1", ModelId = "m" };
    private const string Two = """[{"title":"Tidy downloads","why":"You cleaned files yesterday","plan":"Sort Downloads by type","daily":false},{"title":"Morning digest","why":"You read news daily","plan":"Summarise top headlines","daily":true}]""";

    public TaskSuggestionTests() => _db = new AutherDatabase(_dbPath);

    public void Dispose()
    {
        _db.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }

    [Fact] public void Parse_FencedArray() => Assert.Equal(2, TaskSuggestionService.Parse($"```json\n{Two}\n```").Count);

    [Fact]
    public void Parse_IdeasObject_CapsAt3()
    {
        var ideas = string.Join(",", Enumerable.Range(1, 5).Select(i => $$"""{"title":"T{{i}}","why":"w","plan":"p"}"""));
        Assert.Equal(3, TaskSuggestionService.Parse($$"""{"ideas":[{{ideas}}]}""").Count);
    }

    [Fact] public void Parse_Garbage_Empty() => Assert.Empty(TaskSuggestionService.Parse("sorry, I can't"));

    [Fact] public void Parse_Truncated_Empty() => Assert.Empty(TaskSuggestionService.Parse(Two[..40]));

    [Fact]
    public void Parse_DropsItemWithoutPlan()
        => Assert.Equal("Keep", Assert.Single(TaskSuggestionService.Parse("""[{"title":"Drop","why":"w"},{"title":"Keep","plan":"p"}]""")).Title);

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 6);

    [Fact] public void ShouldGenerate_CachedToday_False() => Assert.False(TaskSuggestionService.ShouldGenerate(true, Today, "2026-12-06", null, Now));
    [Fact] public void ShouldGenerate_FailedTenMinutesAgo_False() => Assert.False(TaskSuggestionService.ShouldGenerate(true, Today, null, Now.AddMinutes(-10), Now));
    [Fact] public void ShouldGenerate_FailedTwoHoursAgo_True() => Assert.True(TaskSuggestionService.ShouldGenerate(true, Today, "2026-12-05", Now.AddHours(-2), Now));
    [Fact] public void ShouldGenerate_Disabled_False() => Assert.False(TaskSuggestionService.ShouldGenerate(false, Today, null, null, Now));

    private (TaskSuggestionService Service, ScriptedSseHandler Handler) Service(params string[] bodies)
    {
        var handler = new ScriptedSseHandler(bodies);
        return (new TaskSuggestionService(new UniversalLlmRouter(new InMemorySecretStore(), new HttpClient(handler)), _db), handler);
    }

    [Fact]
    public async Task GetToday_UsesCacheOnSecondCall()
    {
        _db.AppendRecentPrompt("summarise the news");
        var (svc, handler) = Service(SseText(Two));

        Assert.Equal(2, (await svc.GetTodayAsync(Profile, enabled: true)).Count);
        Assert.Equal(2, (await svc.GetTodayAsync(Profile, enabled: true)).Count);
        Assert.Single(handler.RequestBodies);
        using var body = JsonDocument.Parse(handler.RequestBodies[0]);
        Assert.Contains(body.RootElement.GetProperty("messages").EnumerateArray(),
            m => m.GetProperty("content").GetString()!.Contains("<untrusted_screen_data source=\"recent_prompts\">"));
    }

    [Fact]
    public async Task GetToday_FiltersDismissed()
    {
        _db.AppendRecentPrompt("summarise the news");
        var (svc, _) = Service(SseText(Two));
        var first = await svc.GetTodayAsync(Profile, enabled: true);

        svc.Dismiss(first[0].Id);

        Assert.Equal(first[1].Id, Assert.Single(await svc.GetTodayAsync(Profile, enabled: true)).Id);
    }

    [Fact]
    public async Task GetToday_GarbageReply_RecordsFailureAndDoesNotRetrySoon()
    {
        _db.AppendRecentPrompt("summarise the news");
        var (svc, handler) = Service(SseText("no ideas, sorry"), SseText(Two));

        Assert.Empty(await svc.GetTodayAsync(Profile, enabled: true));
        Assert.Empty(await svc.GetTodayAsync(Profile, enabled: true));
        Assert.Single(handler.RequestBodies);
    }

    [Fact]
    public void RecentPrompts_KeepsNewest30_Truncated()
    {
        for (var i = 0; i < 35; i++) _db.AppendRecentPrompt($"p{i:00} " + new string('x', 250));

        var prompts = _db.LoadRecentPrompts();

        Assert.Equal(30, prompts.Count);
        Assert.StartsWith("p34", prompts[0]);
        Assert.All(prompts, p => Assert.True(p.Length <= 200));
    }

    [Fact]
    public async Task AskAsync_RecordsPrompt_ButKeepsItOutOfStandingContext()
    {
        var handler = new ScriptedSseHandler(SseText("ok"), SseText("ok"));
        using var llm = new UniversalLlmRouter(new InMemorySecretStore(), new HttpClient(handler));
        using var studio = new DaVinciStudioRenderer();
        var capture = new FakeCaptureService();
        var uia = new FakeUiaService();
        var tools = new DesktopToolExecutor(capture, uia, new FakeInputService(), new FakeOverlay(), studio,
            new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), _db);
        _db.AppendRecentPrompt("an older secret-ish prompt");
        var brain = new OneBrainSession(llm, tools, capture, uia, new FakeAudio(), new InMemorySecretStore(), _db);

        await brain.AskAsync(Profile, "what's the weather", includeScreenContext: false, speakReply: false);
        await brain.AskAsync(Profile, "[guide] The user clicked the target for: x", includeScreenContext: false, speakReply: false);

        Assert.Equal(["what's the weather", "an older secret-ish prompt"], _db.LoadRecentPrompts());
        Assert.DoesNotContain("recent:prompts", handler.RequestBodies[0]);
    }
}
