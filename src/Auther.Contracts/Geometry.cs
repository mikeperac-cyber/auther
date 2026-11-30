namespace Auther.Contracts;

/// <summary>Normalized 0–1000 screen coordinate relative to the active capture viewport.</summary>
public readonly record struct NormalizedPoint(double X, double Y)
{
    public static NormalizedPoint Clamped(double x, double y) =>
        new(CoordinateMath.ClampNorm(x), CoordinateMath.ClampNorm(y));
}

/// <summary>Normalized 0–1000 rectangle relative to the active capture viewport.</summary>
public readonly record struct NormalizedRect(double X, double Y, double W, double H)
{
    public NormalizedPoint Center => NormalizedPoint.Clamped(X + W / 2.0, Y + H / 2.0);

    public static NormalizedRect Clamped(double x, double y, double w, double h)
    {
        var cx = CoordinateMath.ClampNorm(x);
        var cy = CoordinateMath.ClampNorm(y);
        var cw = CoordinateMath.ClampNorm(w);
        var ch = CoordinateMath.ClampNorm(h);
        if (cx + cw > 1000.0) cw = Math.Max(0.0, 1000.0 - cx);
        if (cy + ch > 1000.0) ch = Math.Max(0.0, 1000.0 - cy);
        return new(cx, cy, cw, ch);
    }
}

public readonly record struct PixelPoint(int X, int Y);

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public bool Contains(int px, int py) =>
        px >= X && px <= X + Width && py >= Y && py <= Y + Height;
}

public sealed record DisplayInfo(
    string DeviceName,
    int OriginX,
    int OriginY,
    int WidthPx,
    int HeightPx,
    double ScaleFactor,
    bool IsPrimary);

public static class CoordinateMath
{
    public const double MinNorm = 0.0;
    public const double MaxNorm = 1000.0;
    public const double DefaultUiaSnapRadius = 40.0;

    public static double ClampNorm(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return 0.0;
        return Math.Clamp(value, MinNorm, MaxNorm);
    }

    public static PixelPoint NormToPixel(NormalizedPoint norm, DisplayInfo display)
    {
        var nx = ClampNorm(norm.X);
        var ny = ClampNorm(norm.Y);
        var px = display.OriginX + (int)Math.Round((nx / MaxNorm) * Math.Max(1, display.WidthPx));
        var py = display.OriginY + (int)Math.Round((ny / MaxNorm) * Math.Max(1, display.HeightPx));
        return new PixelPoint(px, py);
    }

    public static PixelRect NormRectToPixel(NormalizedRect rect, DisplayInfo display)
    {
        var topLeft = NormToPixel(new NormalizedPoint(rect.X, rect.Y), display);
        var bottomRight = NormToPixel(new NormalizedPoint(rect.X + rect.W, rect.Y + rect.H), display);
        return new PixelRect(
            topLeft.X,
            topLeft.Y,
            Math.Max(1, bottomRight.X - topLeft.X),
            Math.Max(1, bottomRight.Y - topLeft.Y));
    }

    public static NormalizedPoint PixelToNorm(int pixelX, int pixelY, DisplayInfo display)
    {
        var nx = ((pixelX - display.OriginX) / (double)Math.Max(1, display.WidthPx)) * MaxNorm;
        var ny = ((pixelY - display.OriginY) / (double)Math.Max(1, display.HeightPx)) * MaxNorm;
        return NormalizedPoint.Clamped(nx, ny);
    }

    public static NormalizedRect PixelRectToNorm(PixelRect rect, DisplayInfo display)
    {
        var tl = PixelToNorm(rect.X, rect.Y, display);
        var br = PixelToNorm(rect.X + rect.Width, rect.Y + rect.Height, display);
        return NormalizedRect.Clamped(tl.X, tl.Y, Math.Max(0, br.X - tl.X), Math.Max(0, br.Y - tl.Y));
    }

    public static double Distance(NormalizedPoint a, NormalizedPoint b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
