using Auther.Contracts;
using Auther.Core.Llm;
using Auther.Core.OneBrain;
using Auther.Core.Safety;
using Auther.Core.Storage;
using Auther.Drawing3D;
using Xunit;
using static Auther.Tests.AgentsAndRoutinesTests;

namespace Auther.Tests;

public sealed class GuideFlowTests
{
    private static DisplayInfo Display(int x, int y, int w, int h) => new("D1", x, y, w, h, 1.0, true);

    [Fact]
    public void IsHit_InsideRadius_True()
        => Assert.True(GuideClickMatcher.IsHit(new(960, 540, default), new(500, 500), Display(0, 0, 1920, 1080)));

    [Fact]
    public void IsHit_OutsideRadius_False()
        => Assert.False(GuideClickMatcher.IsHit(new(960 + 60, 540, default), new(500, 500), Display(0, 0, 1920, 1080)));

    [Fact]
    public void IsHit_OtherMonitor_False()
        => Assert.False(GuideClickMatcher.IsHit(new(2880, 540, default), new(500, 500), Display(0, 0, 1920, 1080)));

    private const string GuideCall = """{"goal":"7x8","first_step":{"instruction":"Click 7","target":{"x":500,"y":500}}}""";
    private static readonly ProviderProfile Profile = new() { Id = "t", Name = "Test", BaseUrl = "http://127.0.0.1:9/v1", ModelId = "m" };

    private sealed class Rig : IDisposable
    {
        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"auther-guide-{Guid.NewGuid():N}.db");
        private readonly AutherDatabase _db;
        private readonly DaVinciStudioRenderer _studio = new();
        private readonly UniversalLlmRouter _llm;
        public ScriptedSseHandler Handler { get; }
        public FakeOverlay Overlay { get; } = new();
        public DesktopToolExecutor Tools { get; }
        public OneBrainSession Brain { get; }

        public Rig(Action? onChatRequest = null)
        {
            _db = new AutherDatabase(_dbPath);
            var secrets = new InMemorySecretStore();
            var capture = new FakeCaptureService();
            var uia = new FakeUiaService();
            Handler = new ScriptedSseHandler(SseToolCall(CanonicalTools.GuideTask, GuideCall), SseText("ok"), SseText("ok"))
            { OnChatRequest = onChatRequest };
            _llm = new UniversalLlmRouter(secrets, new HttpClient(Handler));
            Tools = new DesktopToolExecutor(capture, uia, new FakeInputService(), Overlay, _studio,
                new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), _db);
            Brain = new OneBrainSession(_llm, Tools, capture, uia, new FakeAudio(), secrets, _db);
        }

        public Task StartGuideAsync() => Brain.AskAsync(Profile, "guide me through 7x8", includeScreenContext: false, speakReply: false);

        public void Dispose()
        {
            _llm.Dispose();
            _studio.Dispose();
            _db.Dispose();
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
    }

    [Fact]
    public async Task OnUserClick_OnTarget_RunsOneGuideTurn()
    {
        using var rig = new Rig();
        await rig.StartGuideAsync();

        Assert.True(await rig.Brain.OnUserClickAsync(Profile, new ScreenClick(960, 540, DateTimeOffset.UtcNow)));

        Assert.Equal(3, rig.Handler.RequestBodies.Count);
        Assert.Contains("[guide] The user clicked the target for: Click 7", rig.Handler.RequestBodies[^1]);
    }

    [Fact]
    public async Task OnUserClick_Miss_DoesNothing()
    {
        using var rig = new Rig();
        await rig.StartGuideAsync();

        Assert.False(await rig.Brain.OnUserClickAsync(Profile, new ScreenClick(100, 100, DateTimeOffset.UtcNow)));
        Assert.Equal(2, rig.Handler.RequestBodies.Count);
    }

    [Fact]
    public async Task OnUserClick_WhileTurnActive_Ignored()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var requests = 0;
        using var rig = new Rig(() =>
        {
            // Hold the turn open on its second request — after guide_task has run.
            if (Interlocked.Increment(ref requests) == 2) { entered.Set(); release.Wait(TimeSpan.FromSeconds(10)); }
        });
        var turn = Task.Run(rig.StartGuideAsync);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

        var started = await rig.Brain.OnUserClickAsync(Profile, new ScreenClick(960, 540, DateTimeOffset.UtcNow));
        release.Set();
        await turn;

        Assert.False(started);
        Assert.Equal(2, rig.Handler.RequestBodies.Count);
    }

    [Fact]
    public async Task ReportGuideStep_DrawsNextTarget()
    {
        using var rig = new Rig();
        await rig.Tools.ExecuteAsync(new ToolCallRequest("c1", CanonicalTools.ReportGuideStep,
            """{"status":"done","next_step":{"instruction":"Click ×","target":{"x":700,"y":500}}}"""),
            SafetyMode.VoiceAuto, preApproved: true);

        Assert.Contains(rig.Overlay.Shown, m => m.Label == "Click ×");
    }
}
