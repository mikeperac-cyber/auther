using Auther.Contracts;

namespace Auther.Core.OneBrain;

/// <summary>Where to put follow-up chips: just below what Auther drew on a display.</summary>
public static class FollowupPlacement
{
    public static NormalizedPoint? Anchor(IReadOnlyList<DrawElement> marks, string displayName)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Add(double x, double y) { minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); }

        foreach (var m in marks)
        {
            // Board marks live in their own window; unbound marks belong to the active display.
            if (m.Surface == DrawSurface.Board || m.Kind == DrawElementKind.Clear) continue;
            if (m.DisplayName is not null && !m.DisplayName.Equals(displayName, StringComparison.OrdinalIgnoreCase)) continue;
            if (m.Points is { Count: > 0 } pts) { foreach (var p in pts) Add(p.X, p.Y); }
            else if (m.Kind == DrawElementKind.Arrow) { Add(m.FromX, m.FromY); Add(m.ToX, m.ToY); }
            else if (m.Kind is DrawElementKind.Circle or DrawElementKind.Pointer or DrawElementKind.NumberBubble)
            { Add(m.X - m.Radius, m.Y - m.Radius); Add(m.X + m.Radius, m.Y + m.Radius); }
            else { Add(m.X, m.Y); Add(m.X + m.W, m.Y + m.H); }
        }
        if (minX == double.MaxValue) return null;
        return new NormalizedPoint(Math.Clamp((minX + maxX) / 2, 80, 920), Math.Clamp(maxY + 30, 40, 940));
    }
}
