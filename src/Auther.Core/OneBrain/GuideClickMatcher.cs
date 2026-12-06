using Auther.Contracts;

namespace Auther.Core.OneBrain;

/// <summary>Decides whether a desktop click landed on the guide's highlighted target.</summary>
public static class GuideClickMatcher
{
    public static bool IsHit(ScreenClick click, NormalizedPoint target, DisplayInfo display, int radiusPx = 48)
    {
        if (!display.ContainsPixel(click.X, click.Y)) return false;
        var px = CoordinateMath.NormToPixel(target, display);
        var r = radiusPx * display.ScaleFactor;
        double dx = click.X - px.X, dy = click.Y - px.Y;
        return dx * dx + dy * dy <= r * r;
    }
}
