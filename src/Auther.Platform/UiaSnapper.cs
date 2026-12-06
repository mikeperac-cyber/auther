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

    /// <summary>
    /// Resolves click names only when a single enabled control has an exact name or a unique
    /// whole-phrase name match. The permissive first-match helper remains for non-click behavior.
    /// </summary>
    public static bool TryFindUniqueControlByName(
        string query,
        IReadOnlyList<UiaElementInfo> controls,
        out UiaElementInfo? match)
    {
        match = null;
        var normalizedQuery = NormalizeMatchText(query);
        if (normalizedQuery.Length == 0 || controls.Count == 0) return false;

        var enabled = controls.Where(control => control.IsEnabled && !string.IsNullOrWhiteSpace(control.Name)).ToArray();
        var exact = enabled.Where(control => string.Equals(
            NormalizeMatchText(control.Name), normalizedQuery, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length == 1)
        {
            match = exact[0];
            return true;
        }
        if (exact.Length > 1) return false;

        var phraseMatches = enabled.Where(control => ContainsWholePhrase(
            NormalizeMatchText(control.Name), normalizedQuery)).ToArray();
        if (phraseMatches.Length != 1) return false;

        match = phraseMatches[0];
        return true;
    }

    internal static string NormalizeMatchText(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    internal static bool ContainsWholePhrase(string text, string phrase)
    {
        if (phrase.Length == 0) return false;
        var start = 0;
        while ((start = text.IndexOf(phrase, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var beforeIsBoundary = start == 0 || !char.IsLetterOrDigit(text[start - 1]);
            var after = start + phrase.Length;
            var afterIsBoundary = after == text.Length || !char.IsLetterOrDigit(text[after]);
            if (beforeIsBoundary && afterIsBoundary) return true;
            start++;
        }
        return false;
    }
}
