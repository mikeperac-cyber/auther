using System.Numerics;
using Auther.Contracts;

namespace Auther.Drawing;

/// <summary>
/// Hand-drawn organic wobble path builders, spring easing, and pen-nib pose evaluation
/// for animated on-screen annotations.
/// </summary>
public static class ScreenPenMath
{
    /// <summary>
    /// A display's rectangle in DIPs inside an overlay window that spans all monitors. XAML lays the
    /// whole window out at one rasterization scale, so every display converts with that scale.
    /// </summary>
    public static (double X, double Y, double Width, double Height) DisplayDipRect(
        DisplayInfo display, int unionMinX, int unionMinY, double windowScale)
    {
        var scale = Math.Max(1.0, windowScale);
        return ((display.OriginX - unionMinX) / scale, (display.OriginY - unionMinY) / scale,
            display.WidthPx / scale, display.HeightPx / scale);
    }

    public static double EaseOutCubic(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        var inv = 1.0 - t;
        return 1.0 - inv * inv * inv;
    }

    public static IReadOnlyList<Vector2> BuildWobblyRect(float x, float y, float w, float h, int seed = 17, float wobbleAmp = 2.2f)
    {
        var rng = new Random(seed);
        var pts = new List<Vector2>();
        AddWobblySegment(pts, new Vector2(x, y), new Vector2(x + w, y), 10, wobbleAmp, rng);
        AddWobblySegment(pts, new Vector2(x + w, y), new Vector2(x + w, y + h), 10, wobbleAmp, rng);
        AddWobblySegment(pts, new Vector2(x + w, y + h), new Vector2(x, y + h), 10, wobbleAmp, rng);
        AddWobblySegment(pts, new Vector2(x, y + h), new Vector2(x, y), 10, wobbleAmp, rng);
        return pts;
    }

    public static IReadOnlyList<Vector2> BuildWobblyCircle(float cx, float cy, float radius, int segments = 40, int seed = 31)
    {
        var rng = new Random(seed);
        var pts = new List<Vector2>(segments + 3);
        // Slight hand-drawn overshoot (375 degrees) like a real marker circle
        var totalAngle = MathF.PI * 2.08f;
        for (var i = 0; i <= segments; i++)
        {
            var t = i / (float)segments;
            var angle = -MathF.PI * 0.5f + t * totalAngle;
            var jitter = ((float)rng.NextDouble() - 0.5f) * MathF.Min(3.0f, radius * 0.06f);
            var r = radius + jitter;
            pts.Add(new Vector2(cx + MathF.Cos(angle) * r, cy + MathF.Sin(angle) * r));
        }
        return pts;
    }

    public static (IReadOnlyList<Vector2> Shaft, IReadOnlyList<Vector2> Head) BuildCurvedArrow(
        Vector2 from,
        Vector2 to,
        int segments = 24)
    {
        var dir = to - from;
        var len = MathF.Max(1f, dir.Length());
        var perp = new Vector2(-dir.Y / len, dir.X / len);
        var mid = (from + to) * 0.5f + perp * MathF.Min(48f, len * 0.16f);

        var shaft = new List<Vector2>(segments + 1);
        for (var i = 0; i <= segments; i++)
        {
            var t = i / (float)segments;
            var inv = 1f - t;
            var p = inv * inv * from + 2f * inv * t * mid + t * t * to;
            shaft.Add(p);
        }

        var tangent = Vector2.Normalize(to - mid);
        var wingLen = Math.Clamp(len * 0.14f, 11f, 22f);
        var left = to - Rotate(tangent, 0.52f) * wingLen;
        var right = to - Rotate(tangent, -0.52f) * wingLen;
        return (shaft, new Vector2[] { left, to, right });
    }

    public static (IReadOnlyList<Vector2> VisiblePoints, PenPose NibPose) EvaluateStroke(
        IReadOnlyList<Vector2> fullPath,
        double progress01)
    {
        if (fullPath.Count == 0)
            return ([], new PenPose(0, 0, -0.6, false, 0));
        if (fullPath.Count == 1)
            return ([fullPath[0]], new PenPose(fullPath[0].X, fullPath[0].Y, -0.6, progress01 < 1.0, 0.8));

        var eased = EaseOutCubic(progress01);
        var lengths = new float[fullPath.Count];
        float totalLen = 0f;
        for (var i = 1; i < fullPath.Count; i++)
        {
            totalLen += Vector2.Distance(fullPath[i - 1], fullPath[i]);
            lengths[i] = totalLen;
        }

        if (totalLen < 0.001f)
            return ([fullPath[0]], new PenPose(fullPath[0].X, fullPath[0].Y, -0.6, false, 0));

        var targetLen = (float)(eased * totalLen);
        var visible = new List<Vector2> { fullPath[0] };
        Vector2 tip = fullPath[0];
        var angle = -0.6;

        for (var i = 1; i < fullPath.Count; i++)
        {
            if (lengths[i] <= targetLen)
            {
                visible.Add(fullPath[i]);
                tip = fullPath[i];
                var d = fullPath[i] - fullPath[i - 1];
                if (d.LengthSquared() > 0.0001f) angle = Math.Atan2(d.Y, d.X);
            }
            else
            {
                var segLen = MathF.Max(0.0001f, lengths[i] - lengths[i - 1]);
                var frac = (targetLen - lengths[i - 1]) / segLen;
                tip = Vector2.Lerp(fullPath[i - 1], fullPath[i], frac);
                visible.Add(tip);
                var d = fullPath[i] - fullPath[i - 1];
                if (d.LengthSquared() > 0.0001f) angle = Math.Atan2(d.Y, d.X);
                break;
            }
        }

        var isDown = progress01 is > 0.0 and < 0.995;
        var pressure = isDown ? 0.65 + 0.35 * Math.Sin(progress01 * Math.PI) : 0.0;
        return (visible, new PenPose(tip.X, tip.Y, angle, isDown, pressure));
    }

    /// <summary>Hand-drawn wavy underline: a sine-ish squiggle spanning (x1,y1)→(x2,y2).</summary>
    public static IReadOnlyList<Vector2> BuildWavyUnderline(float x1, float y1, float x2, float y2, int segments = 28, int seed = 7)
    {
        var rng = new Random(seed);
        var pts = new List<Vector2>(segments + 1);
        var dir = new Vector2(x2 - x1, y2 - y1);
        var len = MathF.Max(1f, dir.Length());
        var perp = new Vector2(-dir.Y / len, dir.X / len);
        var amp = Math.Clamp(len * 0.045f, 2.5f, 7f);
        var phase = (float)rng.NextDouble() * MathF.PI * 2f;
        for (var i = 0; i <= segments; i++)
        {
            var t = i / (float)segments;
            var wave = MathF.Sin(t * MathF.PI * 2.2f + phase) * amp
                     + MathF.Sin(t * MathF.PI * 5.1f + phase * 1.7f) * amp * 0.35f;
            pts.Add(Vector2.Lerp(new Vector2(x1, y1), new Vector2(x2, y2), t) + perp * wave);
        }
        return pts;
    }

    private static void AddWobblySegment(List<Vector2> pts, Vector2 a, Vector2 b, int steps, float amp, Random rng)
    {
        var dir = b - a;
        var len = MathF.Max(1f, dir.Length());
        var perp = new Vector2(-dir.Y / len, dir.X / len);
        for (var i = 0; i < steps; i++)
        {
            var t = i / (float)steps;
            var edgeFade = MathF.Sin(t * MathF.PI);
            var offset = ((float)rng.NextDouble() - 0.5f) * 2f * amp * edgeFade;
            pts.Add(Vector2.Lerp(a, b, t) + perp * offset);
        }
        pts.Add(b);
    }

    private static Vector2 Rotate(Vector2 v, float rad)
    {
        var c = MathF.Cos(rad);
        var s = MathF.Sin(rad);
        return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }
}
