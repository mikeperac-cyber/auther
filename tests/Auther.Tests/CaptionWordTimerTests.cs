using System.Text.Json;
using Auther.Contracts;
using Auther.Core.OneBrain;
using Xunit;

namespace Auther.Tests;

public sealed class CaptionWordTimerTests
{
    [Fact] public void WordsSpokenAt_Start_IsZero() => Assert.Equal(0, CaptionWordTimer.WordsSpokenAt("one two three", TimeSpan.Zero, 1.0));
    [Fact] public void WordsSpokenAt_OneSecond_AtRate1_IsTwo() => Assert.Equal(2, CaptionWordTimer.WordsSpokenAt("a b c d e", TimeSpan.FromSeconds(1), 1.0));
    [Fact] public void WordsSpokenAt_Long_ClampsToWordCount() => Assert.Equal(3, CaptionWordTimer.WordsSpokenAt("a b c", TimeSpan.FromMinutes(1), 1.0));
    [Fact]
    public void AppPreferences_OldJson_CaptionsOff()
        => Assert.False(JsonSerializer.Deserialize<AppPreferences>("{\"ExcludeFromCapture\":true}")!.CaptionsEnabled);
}
