namespace Auther.Core.OneBrain;

/// <summary>Frame-by-frame character counts for writing new note text out, capped so long notes still finish quickly.</summary>
public static class NoteRevealPlan
{
    public static IReadOnlyList<int> Steps(int newChars, int frameMs = 30, int maxMs = 1800)
    {
        if (newChars <= 0) return [];
        // At least one new character per frame keeps the counts strictly increasing.
        var frames = Math.Min(newChars, Math.Max(1, maxMs / Math.Max(1, frameMs)));
        return Enumerable.Range(1, frames).Select(i => (int)Math.Ceiling((double)newChars * i / frames)).ToList();
    }
}
