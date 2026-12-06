namespace Auther.Core.OneBrain;

/// <summary>Estimates how many words of a sentence have been spoken, to light captions word by word.</summary>
public static class CaptionWordTimer
{
    private const double WordsPerSecondAtRate1 = 2.6;

    public static int WordsSpokenAt(string text, TimeSpan elapsed, double speechRate)
    {
        var count = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var spoken = (int)Math.Floor(Math.Max(0, elapsed.TotalSeconds) * WordsPerSecondAtRate1 * Math.Max(0.1, speechRate));
        return Math.Clamp(spoken, 0, count);
    }
}
