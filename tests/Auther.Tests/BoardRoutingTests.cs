using System.Text.Json;
using Auther.Contracts;
using Auther.Core.OneBrain;
using Auther.Core.Safety;
using Auther.Core.Storage;
using Auther.Drawing3D;
using Xunit;
using static Auther.Tests.AgentsAndRoutinesTests;

namespace Auther.Tests;

public sealed class BoardRoutingTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"auther-board-{Guid.NewGuid():N}.db");
    private readonly AutherDatabase _db;
    private readonly DaVinciStudioRenderer _studio = new();
    private readonly FakeOverlay _overlay = new();
    private readonly DesktopToolExecutor _tools;

    public BoardRoutingTests()
    {
        _db = new AutherDatabase(_dbPath);
        _tools = new DesktopToolExecutor(new FakeCaptureService(), new FakeUiaService(), new FakeInputService(), _overlay, _studio,
            new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), _db);
    }

    public void Dispose()
    {
        _studio.Dispose();
        _db.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }

    private static readonly object Program = new
    {
        board_title = "multiplication",
        steps = new object[]
        {
            new { say = "7 rows", elements = new object[] { new { type = "text", surface = "board", x = 100, y = 100, label = "7 rows of 8" } } },
            new { say = "like your calculator", elements = new object[] { new { type = "circle", x = 500, y = 200 } } },
            new { say = "56", elements = new object[] { new { type = "text", surface = "board", x = 100, y = 300, label = "= 56" } } }
        }
    };

    private Task<ToolExecutionResult> RunAsync() =>
        _tools.ExecuteAsync(new ToolCallRequest("c1", CanonicalTools.DrawOnScreen, JsonSerializer.Serialize(Program)),
            SafetyMode.VoiceAuto, preApproved: true);

    [Fact]
    public async Task DrawProgram_BoardElements_GoToBoard_ScreenElementsToOverlay()
    {
        var board = new FakeOverlay();
        var titles = new List<string>();
        _tools.OpenBoard = t => { titles.Add(t); return board; };
        _tools.IsBoardOpen = () => true;

        var result = await RunAsync();

        Assert.True(result.Success, result.Output);
        Assert.Equal(["multiplication"], titles);
        Assert.Equal(2, board.Appended.Count);
        Assert.All(board.Appended, e => Assert.Equal(DrawSurface.Board, e.Surface));
        var circle = Assert.Single(_overlay.Appended);
        Assert.Equal(DrawElementKind.Circle, circle.Kind);
    }

    [Fact]
    public async Task DrawProgram_BoardClosedMidProgram_ReopensBoard()
    {
        var opens = 0;
        var open = true;
        _tools.OpenBoard = _ => { opens++; open = true; return new FakeOverlay(); };
        _tools.IsBoardOpen = () => open;
        _tools.SpeakLineAsync = say => { if (say == "7 rows") open = false; return Task.CompletedTask; };

        var result = await RunAsync();

        Assert.True(result.Success, result.Output);
        Assert.Equal(2, opens);
    }

    [Fact]
    public async Task DrawProgram_BoardElements_NoOpenBoard_FailsWithMessage()
    {
        var result = await RunAsync();

        Assert.False(result.Success);
        Assert.Contains("board", result.Output);
    }
}
