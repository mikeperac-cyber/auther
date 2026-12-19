using Auther.Contracts;
using Auther.Core.Storage;
using Auther.Platform;
using Xunit;

namespace Auther.Tests;

public sealed class ContractsAndPlatformTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static ScreenReadingSnapshot OcrSnap(string device) =>
        new(new ForegroundSignature(nint.Zero, "t", "t", ""), "", [],
            new DisplayInfo(device, 0, 0, 1920, 1080, 1.0, true), T0);

    [Fact]
    public void AudioConfig_OldJson_UsesDefaultOutputDevice()
        => Assert.Equal(-1, System.Text.Json.JsonSerializer.Deserialize<AudioConfig>("{\"SpeechRate\":1.0}")!.OutputDeviceIndex);

    [Fact]
    public void OcrCache_SameDisplayWithinTtl_IsUsable() =>
        Assert.True(WindowsScreenReaderService.IsCacheUsable(OcrSnap("A"), T0, T0.AddMilliseconds(2999), "a"));

    [Fact]
    public void OcrCache_DifferentDisplay_IsNotUsable() =>
        Assert.False(WindowsScreenReaderService.IsCacheUsable(OcrSnap("A"), T0, T0.AddMilliseconds(100), "B"));

    [Fact]
    public void OcrCache_Expired_IsNotUsable() =>
        Assert.False(WindowsScreenReaderService.IsCacheUsable(OcrSnap("A"), T0, T0.AddMilliseconds(3001), "A"));

    [Fact]
    public void OcrCache_Null_IsNotUsable() =>
        Assert.False(WindowsScreenReaderService.IsCacheUsable(null, T0, T0, "A"));

    [Fact]
    public void CoordinateMath_ClampsOutOfBoundsAndNaN()
    {
        Assert.Equal(0.0, CoordinateMath.ClampNorm(double.NaN));
        Assert.Equal(0.0, CoordinateMath.ClampNorm(double.PositiveInfinity));
        Assert.Equal(0.0, CoordinateMath.ClampNorm(-50.0));
        Assert.Equal(1000.0, CoordinateMath.ClampNorm(1450.0));

        var rect = NormalizedRect.Clamped(950, 960, 200, 100);
        Assert.Equal(50.0, rect.W);
        Assert.Equal(40.0, rect.H);
    }

    [Fact]
    public void CoordinateMath_RoundTripsAcrossSecondaryMonitorOrigin()
    {
        var display = new DisplayInfo("DISPLAY2", 1920, 0, 2560, 1440, 1.25, false);
        var norm = new NormalizedPoint(250, 500);
        var px = CoordinateMath.NormToPixel(norm, display);

        Assert.Equal(1920 + 640, px.X);
        Assert.Equal(720, px.Y);

        var back = CoordinateMath.PixelToNorm(px.X, px.Y, display);
        Assert.InRange(back.X, 249.5, 250.5);
        Assert.InRange(back.Y, 499.5, 500.5);
    }

    [Fact]
    public void CoordinateMath_KeepsPointEdgesInsideNegativeOriginDisplayAndPreservesRectEdges()
    {
        var display = new DisplayInfo("NEGATIVE", -2560, -900, 2560, 1440, 1.5, false);

        Assert.Equal(new PixelPoint(-2560, -900), CoordinateMath.NormToPixel(new NormalizedPoint(0, 0), display));
        Assert.Equal(new PixelPoint(-1, 539), CoordinateMath.NormToPixel(new NormalizedPoint(1000, 1000), display));
        Assert.Equal(new PixelPoint(-1280, -180), CoordinateMath.NormToPixel(new NormalizedPoint(500, 500), display));

        var pixelRect = CoordinateMath.NormRectToPixel(new NormalizedRect(900, 900, 100, 100), display);
        Assert.Equal(new PixelRect(-256, 396, 256, 144), pixelRect);
    }

    [Fact]
    public void UiaSnapper_SnapsWithin40UnitsAndIgnoresDisabledControls()
    {
        var controls = new List<UiaElementInfo>
        {
            new("DisabledBtn", "Button", "btn0", new NormalizedRect(490, 490, 20, 20), IsEnabled: false, IsFocusable: true),
            new("Save", "Button", "btnSave", new NormalizedRect(510, 510, 20, 20), IsEnabled: true, IsFocusable: true)
        };

        var snap = UiaSnapper.SnapPoint(new NormalizedPoint(500, 500), controls);
        Assert.True(snap.Snapped);
        Assert.Equal("Save", snap.MatchedControl?.Name);
        Assert.Equal(520, snap.Point.X);
        Assert.Equal(520, snap.Point.Y);

        var tooFar = UiaSnapper.SnapPoint(new NormalizedPoint(100, 100), controls);
        Assert.False(tooFar.Snapped);
        Assert.Equal(100, tooFar.Point.X);
    }

    [Fact]
    public void VoiceCatalog_ExposesMultipleStudioVoicesAndPersistsAudioConfig()
    {
        Assert.True(VoiceCatalog.KokoroVoices.Count >= 12);
        Assert.True(VoiceCatalog.ElevenLabsVoices.Count >= 6);
        Assert.True(VoiceCatalog.OpenAiVoices.Count >= 8);
        Assert.NotNull(VoiceCatalog.Find(TtsBackend.KokoroLocalNeural, "af_heart"));
        Assert.NotNull(VoiceCatalog.Find(TtsBackend.KokoroLocalNeural, "blend:heart+bella"));
        Assert.NotNull(VoiceCatalog.Find(TtsBackend.ElevenLabs, "9BWtsMINqrJLrRacOk9x"));

        var dbPath = Path.Combine(Path.GetTempPath(), $"auther-audio-{Guid.NewGuid():N}.db");
        try
        {
            using var db = new AutherDatabase(dbPath);
            var cfg = new AudioConfig
            {
                TtsBackend = TtsBackend.KokoroLocalNeural,
                KokoroVoiceId = "am_michael",
                SpeechRate = 1.12,
                DrawingFoleyEnabled = false
            };
            db.SaveAudioConfig(cfg);
            var loaded = db.LoadAudioConfig();
            Assert.Equal(TtsBackend.KokoroLocalNeural, loaded.TtsBackend);
            Assert.Equal("am_michael", loaded.KokoroVoiceId);
            Assert.Equal(1.12, loaded.SpeechRate);
            Assert.False(loaded.DrawingFoleyEnabled);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void ScreenReader_MatchesOcrLinesAndPersistsAppPreferences()
    {
        var display = new DisplayInfo("PRIMARY", 0, 0, 1920, 1080, 1.0, true);
        var snap = new ScreenReadingSnapshot(
            new ForegroundSignature(nint.Zero, "Quarterly Report - Chrome", "chrome", ""),
            "Quarterly Revenue\nSubmit Proposal",
            [
                new ScreenTextLine("Quarterly Revenue", new NormalizedRect(120, 140, 200, 28)),
                new ScreenTextLine("Submit Proposal", new NormalizedRect(680, 820, 160, 34))
            ],
            display,
            DateTimeOffset.UtcNow);

        var hit = WindowsScreenReaderService.MatchQueryInSnapshot(snap, "Submit");
        Assert.NotNull(hit);
        Assert.InRange(hit.Value.Center.X, 759, 761);
        Assert.InRange(hit.Value.Center.Y, 836, 838);

        var digest = WindowsScreenReaderService.BuildCompactDigest(snap);
        Assert.Contains("Quarterly Revenue", digest);
        Assert.Contains("chrome", digest);

        var dbPath = Path.Combine(Path.GetTempPath(), $"auther-prefs-{Guid.NewGuid():N}.db");
        try
        {
            using var db = new AutherDatabase(dbPath);
            db.SaveAppPreferences(new AppPreferences
            {
                ExcludeFromCapture = false,
                FullscreenGuard = true,
                CursorColorHex = "#2D7FF9",
                HideCursor = true
            });
            var loaded = db.LoadAppPreferences();
            Assert.False(loaded.ExcludeFromCapture);
            Assert.Equal("#2D7FF9", loaded.CursorColorHex);
            Assert.True(loaded.HideCursor);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public async Task WindowsScreenReaderService_RunsLiveWinRtOcrOnRenderedText()
    {
        var capture = new DxgiScreenCaptureService();
        var uia = new WindowsUiaService();
        var reader = new WindowsScreenReaderService(capture, uia);

        using var bmp = new System.Drawing.Bitmap(800, 300, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.White);
            using var font = new System.Drawing.Font("Segoe UI", 34, System.Drawing.FontStyle.Bold);
            g.DrawString("Auther Studio OCR Ready", font, System.Drawing.Brushes.Black, 40, 120);
        }

        var display = new DisplayInfo("TEST", 0, 0, 800, 300, 1.0, true);
        var fg = new ForegroundSignature(nint.Zero, "Test Document", "notepad", "");
        var snap = await reader.RecognizeBitmapAsync(bmp, display, fg);

        Assert.NotEmpty(snap.Lines);
        Assert.Contains("Auther", snap.FullText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OCR", snap.FullText, StringComparison.OrdinalIgnoreCase);
        var hit = WindowsScreenReaderService.MatchQueryInSnapshot(snap, "Studio");
        Assert.NotNull(hit);
        Assert.InRange(hit.Value.Y, 300, 750);
    }

    [Fact]
    public async Task WasapiAudioService_InterruptingSpeakNeverThrowsOperationCanceled()
    {
        // Live hardware test: needs a real audio endpoint. Skip (by returning) on CI boxes without one,
        // or when AUTHER_SKIP_LIVE_AUDIO=1, so the suite stays runnable anywhere.
        if (Environment.GetEnvironmentVariable("AUTHER_SKIP_LIVE_AUDIO") == "1") return;
        try { if (NAudio.Wave.WaveOut.DeviceCount == 0) return; }
        catch { return; }

        using var audio = new WasapiAudioService();
        var cfg = new AudioConfig { TtsBackend = TtsBackend.WindowsSpeech };
        using var cts = new CancellationTokenSource();

        // Start a speech utterance, rapidly interrupt it via StopSpeaking & CancellationToken,
        // and verify SpeakAsync returns cleanly (never throws 0x800704C7 / OperationCanceledException into WinUI async void).
        var first = audio.SpeakAsync("Testing rapid speech cancellation safety so WinUI never hits stowed exception 800704c7.", cfg, ct: cts.Token);
        await Task.Delay(80);
        audio.StopSpeaking();
        cts.Cancel();

        var ex = await Record.ExceptionAsync(() => first);
        Assert.Null(ex);
    }

    [Fact]
    public void LocalWhisperSttService_TrimsSilenceNormalizesQuietAudioAndStripsArtifacts()
    {
        // Build a 16kHz 16-bit mono WAV: 1.5s silence + 0.5s quiet 440Hz tone + 1.5s silence
        using var ms = new MemoryStream();
        using (var writer = new NAudio.Wave.WaveFileWriter(ms, new NAudio.Wave.WaveFormat(16000, 16, 1)))
        {
            var silence = new float[24000]; // 1.5s
            writer.WriteSamples(silence, 0, silence.Length);

            var tone = new float[8000]; // 0.5s quiet speech amplitude (0.08)
            for (var i = 0; i < tone.Length; i++)
                tone[i] = 0.08f * MathF.Sin(2f * MathF.PI * 440f * i / 16000f);
            writer.WriteSamples(tone, 0, tone.Length);

            writer.WriteSamples(silence, 0, silence.Length);
        }

        var cleaned = LocalWhisperSttService.ExtractAndCleanPcm16k(ms.ToArray());
        // Original was 56,000 samples (3.5s); trimmed should be ~0.9s (~14,400 samples)
        Assert.InRange(cleaned.Length, 8000, 20000);
        // Auto-gain should boost quiet 0.08 peak up above 0.50 for crisp Whisper recognition
        var peak = cleaned.Max(MathF.Abs);
        Assert.True(peak > 0.50f, $"Expected auto-gain peak > 0.50, got {peak}");

        Assert.Equal("Open Notepad", LocalWhisperSttService.CleanWhisperSegment("[BLANK_AUDIO] Open Notepad (music)"));
    }

    [Fact]
    public async Task LocalWhisperSttService_TranscribesRealSpeechAccuratelyAndFast()
    {
        // Live engine test: only runs where the Whisper model has been downloaded; otherwise it is a no-op.
        var modelPath = Path.Combine(LocalWhisperSttService.GetModelsDir(), "ggml-base.en-q5_1.bin");
        if (!File.Exists(modelPath)) return;

        // Synthesize a clean 16kHz mono WAV phrase and run it through the real Whisper.cpp native engine
        byte[] wavBytes;
        using (var synth = new System.Speech.Synthesis.SpeechSynthesizer())
        using (var pcmMs = new MemoryStream())
        {
            synth.SetOutputToAudioStream(pcmMs, new System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono));
            synth.Speak("Open Notepad and read my screen aloud.");
            var pcm = pcmMs.ToArray();
            using var wavMs = new MemoryStream();
            using (var writer = new NAudio.Wave.WaveFileWriter(wavMs, new NAudio.Wave.WaveFormat(16000, 16, 1)))
                writer.Write(pcm, 0, pcm.Length);
            wavBytes = wavMs.ToArray();
        }

        using var stt = new LocalWhisperSttService();
        await stt.WarmupAsync("en");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var transcript = await stt.TranscribeWavAsync(wavBytes, "en", "Auther, Notepad, Chrome");
        sw.Stop();

        Assert.Contains("Notepad", transcript, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("screen", transcript, StringComparison.OrdinalIgnoreCase);
        Assert.True(sw.ElapsedMilliseconds < 4000, $"Expected fast local Whisper transcription, took {sw.ElapsedMilliseconds}ms: {transcript}");
    }
}
