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

/// <summary>
/// A live voice turn that hits an approval gate must continue after the user decides — like jobs do —
/// instead of silently executing the tool and ending the turn.
/// </summary>
public sealed class VoiceApprovalResumeTests
{
    private static readonly ProviderProfile Profile = new() { Id = "t", Name = "Test", BaseUrl = "http://127.0.0.1:9/v1", ModelId = "m" };

    [Fact]
    public async Task VoiceApproval_ApproveExecutesOnceAndResumesTheModelRound()
    {
        using var h = new Harness(
            SseToolCall(CanonicalTools.ClickUiElement, """{"x":500,"y":500}"""),
            SseText("Done — clicked it."));
        var deltas = new List<string>();
        var phases = new List<NotchActivityPhase>();
        var executed = new List<ToolExecutionResult>();
        var resolvedIds = new List<string>();
        h.Brain.AssistantTextDelta += (_, d) => deltas.Add(d);
        h.Brain.PhaseChanged += (_, p) => phases.Add(p);
        h.Brain.ToolExecuted += (_, r) => executed.Add(r);
        h.Runner.ApprovalResolved += (_, id) => resolvedIds.Add(id);

        var first = await h.Brain.AskAsync(Profile, "press the big button please", includeScreenContext: false, speakReply: false)
            .WaitAsync(TimeSpan.FromSeconds(20));
        var pending = Assert.Single(h.Db.LoadPendingApprovals());
        Assert.Equal(CanonicalTools.ClickUiElement, pending.ToolName);
        Assert.Null(pending.JobId);
        Assert.Equal(0, h.Input.ClickCount);
        Assert.Single(h.Handler.RequestBodies);

        // A mismatched or stale approval must not consume this paused turn or execute anything.
        var mismatched = await h.Brain.ResumeAfterApprovalAsync(
            pending with { Id = "not-this-approval" },
            new ToolExecutionResult("not-this-approval", pending.ToolName, true, "should not run"));
        Assert.Null(mismatched);
        Assert.True(h.Brain.IsApprovalPendingFor(pending.Id));
        Assert.Equal(0, h.Input.ClickCount);
        Assert.Single(h.Handler.RequestBodies);

        await h.Runner.ResolveApprovalAsync(new ApprovalDecision(pending.Id, ApprovalDecisionKind.Approve), SafetyMode.ConfirmEvery)
            .WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Empty(h.Db.LoadPendingApprovals());
        Assert.Equal(1, h.Input.ClickCount); // executed exactly once
        Assert.Equal(2, h.Handler.RequestBodies.Count); // the model got a second round after approval
        Assert.Contains("click_ui_element", h.Handler.RequestBodies[1]);
        Assert.Contains(deltas, d => d.Contains("Done — clicked it."));
        Assert.False(h.Brain.IsTurnActive);
        Assert.Equal(NotchActivityPhase.Idle, phases.Last());
        Assert.Equal(pending.Id, Assert.Single(resolvedIds));
        Assert.True(executed.Last().Success);
    }

    [Fact]
    public async Task VoiceApproval_CancelDoesNotExecuteTheToolButStillLetsTheModelRespond()
    {
        using var h = new Harness(
            SseToolCall(CanonicalTools.ClickUiElement, """{"x":500,"y":500}"""),
            SseText("Okay, I won't click it."));
        var deltas = new List<string>();
        h.Brain.AssistantTextDelta += (_, d) => deltas.Add(d);

        await h.Brain.AskAsync(Profile, "press the big button please", includeScreenContext: false, speakReply: false)
            .WaitAsync(TimeSpan.FromSeconds(20));
        var pending = Assert.Single(h.Db.LoadPendingApprovals());

        await h.Runner.ResolveApprovalAsync(new ApprovalDecision(pending.Id, ApprovalDecisionKind.Cancel), SafetyMode.ConfirmEvery)
            .WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(0, h.Input.ClickCount);
        Assert.Empty(h.Db.LoadPendingApprovals());
        Assert.Equal(2, h.Handler.RequestBodies.Count);
        Assert.Contains(deltas, d => d.Contains("Okay, I won't click it."));
        Assert.False(h.Brain.IsTurnActive);
    }

    [Fact]
    public async Task VoiceApproval_TrailingCallsInTheSameRoundWaitForApprovalAndThenRun()
    {
        using var h = new Harness(
            TwoToolCallsSse(
                (CanonicalTools.McpCall, """{"server_id":"srv","tool_name":"write","arguments":{}}"""),
                (CanonicalTools.ClickUiElement, """{"x":500,"y":500}""")),
            SseText("all done"));
        h.Brain.SafetyMode = SafetyMode.VoiceAuto; // mcp_call is gated, click is auto-allowed
        var deltas = new List<string>();
        h.Brain.AssistantTextDelta += (_, d) => deltas.Add(d);

        await h.Brain.AskAsync(Profile, "do both things please", includeScreenContext: false, speakReply: false)
            .WaitAsync(TimeSpan.FromSeconds(20));
        var pending = Assert.Single(h.Db.LoadPendingApprovals());
        Assert.Equal(CanonicalTools.McpCall, pending.ToolName);
        Assert.Equal(0, h.Input.ClickCount); // trailing auto-allowed click must NOT run before consent

        await h.Runner.ResolveApprovalAsync(new ApprovalDecision(pending.Id, ApprovalDecisionKind.Approve), SafetyMode.VoiceAuto)
            .WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(1, h.Input.ClickCount); // queued call now runs, after approval
        Assert.Empty(h.Db.LoadPendingApprovals());
        Assert.Equal(2, h.Handler.RequestBodies.Count);
        Assert.Contains(deltas, d => d.Contains("all done"));
    }

    private static string TwoToolCallsSse((string Name, string Args) first, (string Name, string Args) second)
    {
        var calls = new object[]
        {
            new { index = 0, id = "call_a", type = "function", function = new { name = first.Name, arguments = first.Args } },
            new { index = 1, id = "call_b", type = "function", function = new { name = second.Name, arguments = second.Args } },
        };
        return $"data: {JsonSerializer.Serialize(new { choices = new[] { new { delta = new { tool_calls = calls } } } })}\n\ndata: [DONE]\n\n";
    }

    private sealed class Harness : IDisposable
    {
        private readonly DaVinciStudioRenderer _studio = new();

        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "auther-voice-approval-" + Guid.NewGuid().ToString("N"));
        public AutherDatabase Db { get; }
        public ScriptedSseHandler Handler { get; }
        public UniversalLlmRouter Llm { get; }
        public DesktopToolExecutor Tools { get; }
        public OneBrainSession Brain { get; }
        public AutonomousJobRunner Runner { get; }
        public FakeInputService Input { get; } = new();

        public Harness(params string[] sseBodies)
        {
            Directory.CreateDirectory(Dir);
            Db = new AutherDatabase(Path.Combine(Dir, "auther.db"));
            var secrets = new InMemorySecretStore();
            var capture = new FakeCaptureService();
            var uia = new FakeUiaService();
            Handler = new ScriptedSseHandler(sseBodies);
            Llm = new UniversalLlmRouter(secrets, new HttpClient(Handler));
            Tools = new DesktopToolExecutor(capture, uia, Input, new FakeOverlay(), _studio,
                new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), Db);
            Brain = new OneBrainSession(Llm, Tools, capture, uia, new FakeAudio(), secrets, Db)
            {
                SafetyMode = SafetyMode.ConfirmEvery
            };
            Runner = new AutonomousJobRunner(Db, new JobWorkspaceManager(Path.Combine(Dir, "jobs")), Llm, Tools, Brain);
        }

        public void Dispose()
        {
            try { Llm.Dispose(); } catch { }
            try { _studio.Dispose(); } catch { }
            try { Db.Dispose(); } catch { }
            try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); } catch { }
        }
    }
}
