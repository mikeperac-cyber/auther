using Auther.Contracts;
using Auther.Core.OneBrain;
using Xunit;

namespace Auther.Tests;

public sealed class FollowupPlacementTests
{
    private static DrawElement Box(double x, double y, double w, double h, string display = "D1", DrawSurface surface = DrawSurface.Screen) =>
        new() { Kind = DrawElementKind.Box, X = x, Y = y, W = w, H = h, DisplayName = display, Surface = surface };

    [Fact] public void Anchor_NoMarks_Null() => Assert.Null(FollowupPlacement.Anchor([], "D1"));

    [Fact]
    public void Anchor_BelowBox() => Assert.Equal(new NormalizedPoint(500, 330), FollowupPlacement.Anchor([Box(400, 200, 200, 100)], "D1"));

    [Fact]
    public void Anchor_NearBottomEdge_Clamped() => Assert.Equal(940, FollowupPlacement.Anchor([Box(400, 900, 200, 90)], "D1")!.Value.Y);

    [Fact]
    public void Anchor_IgnoresOtherDisplay() => Assert.Null(FollowupPlacement.Anchor([Box(400, 200, 200, 100, "D2")], "D1"));

    [Fact]
    public void Anchor_IgnoresBoardMarks() => Assert.Null(FollowupPlacement.Anchor([Box(400, 200, 200, 100, surface: DrawSurface.Board)], "D1"));
}
