using Auther.Contracts;

namespace Auther.Platform;

/// <summary>Snaps model-chosen 0–1000 points to the nearest real interactive UIA control within 40 normalized units.</summary>
public static class UiaSnapper
{
    public sealed record SnapResult(
        NormalizedPoint Point,
        bool Snapped,
        UiaElementInfo? MatchedControl,
        double Distance);

    public static SnapResult SnapPoint(
        NormalizedPoint candidate,
        IReadOnlyList<UiaElementInfo> controls,
        double maxSnapRadius = CoordinateMath.DefaultUiaSnapRadius)
    {
        var clamped = NormalizedPoint.Clamped(candidate.X, candidate.Y);
        if (controls.Count == 0 || maxSnapRadius <= 0)
            return new SnapResult(clamped, false, null, double.PositiveInfinity);

        UiaElementInfo? best = null;
        var bestDist = double.PositiveInfinity;

        foreach (var ctrl in controls)
        {
            if (!ctrl.IsEnabled) continue;
            var center = ctrl.Bounds.Center;
            var dist = CoordinateMath.Distance(clamped, center);
            if (dist <= maxSnapRadius && dist < bestDist)
            {
                bestDist = dist;
                best = ctrl;
            }
        }

        return best is not null
            ? new SnapResult(best.Bounds.Center, true, best, bestDist)
            : new SnapResult(clamped, false, null, bestDist);
    }

    public static UiaElementInfo? FindControlByName(string query, IReadOnlyList<UiaElementInfo> controls)
    {
        if (string.IsNullOrWhiteSpace(query) || controls.Count == 0) return null;
        var trimmed = query.Trim();

        // Exact match first, then contains match
        return controls.FirstOrDefault(c => c.IsEnabled && string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            ?? controls.FirstOrDefault(c => c.IsEnabled && c.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            ?? controls.FirstOrDefault(c => c.IsEnabled && c.AutomationId.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
    }
}
