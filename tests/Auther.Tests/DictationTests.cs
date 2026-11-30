using Auther.Core.Dictation;
using Auther.Core.Storage;
using Xunit;

namespace Auther.Tests;

public sealed class DictationTests
{
    [Fact]
    public void DictationHotkeyStateMachine_DistinguishesHoldVsTapLatch()
    {
        var sm = new DictationHotkeyStateMachine(TimeSpan.FromMilliseconds(300));
        var t0 = DateTimeOffset.UtcNow;

        // Hold >= 300ms stops immediately on release
        Assert.Equal((true, false), sm.OnKeyChanged(true, t0));
        Assert.Equal((false, true), sm.OnKeyChanged(false, t0.AddMilliseconds(450)));
        Assert.Equal(DictationHotkeyState.Idle, sm.State);

        // Quick tap < 300ms latches hands-free; second tap stops
        Assert.Equal((true, false), sm.OnKeyChanged(true, t0.AddSeconds(2)));
        Assert.Equal((false, false), sm.OnKeyChanged(false, t0.AddSeconds(2).AddMilliseconds(120)));
        Assert.Equal(DictationHotkeyState.HandsFreeLatched, sm.State);
        Assert.Equal((false, true), sm.OnKeyChanged(true, t0.AddSeconds(5)));
        Assert.Equal(DictationHotkeyState.Idle, sm.State);
    }

    [Fact]
    public void DictationCorrectionDetector_LearnsSingleTokenCorrectionAndIgnoresUnrelatedEdits()
    {
        var learned = DictationCorrectionDetector.DetectCorrection(
            "Open author desktop now",
            "Open Auther desktop now");
        Assert.NotNull(learned);
        Assert.Equal("author", learned.Value.Misheard);
        Assert.Equal("Auther", learned.Value.Corrected);

        // Unrelated deletion / full rewrite must be ignored
        Assert.Null(DictationCorrectionDetector.DetectCorrection("Open author desktop now", "Never mind"));
    }

    [Fact]
    public void AutherDatabase_PersistsVocabularyAndAppliesBias()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"auther-test-{Guid.NewGuid():N}.db");
        try
        {
            using var db = new AutherDatabase(dbPath);
            db.UpsertCorrection("author", "Auther");
            var vocab = db.LoadCorrections();
            Assert.Single(vocab);

            var fixedText = DictationCorrectionDetector.ApplyLearnedVocabulary("Please launch author now.", vocab);
            Assert.Equal("Please launch Auther now.", fixedText);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }
}
