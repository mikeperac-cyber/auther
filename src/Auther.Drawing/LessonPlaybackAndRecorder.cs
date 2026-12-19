using Auther.Contracts;

namespace Auther.Drawing;

/// <summary>Replays structured guided drawing + voice lessons frame-by-frame.</summary>
public sealed class LessonPlaybackEngine
{
    private readonly IOverlayCanvas _overlay;
    private readonly IAudioService _audio;

    public LessonPlaybackEngine(IOverlayCanvas overlay, IAudioService audio)
    {
        _overlay = overlay;
        _audio = audio;
    }

    public async Task PlayAsync(LessonPlaybackScript script, AudioConfig audioConfig, CancellationToken ct = default)
    {
        var ordered = script.Frames.OrderBy(f => f.Timestamp).ToList();
        var prev = TimeSpan.Zero;
        foreach (var frame in ordered)
        {
            ct.ThrowIfCancellationRequested();
            var delay = frame.Timestamp - prev;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, ct);
            prev = frame.Timestamp;

            _overlay.ShowElements(frame.Elements, frame.Caption);
            if (!string.IsNullOrWhiteSpace(frame.SpokenText))
                await _audio.SpeakAsync(frame.SpokenText, audioConfig, ct: ct);
        }
    }
}

/// <summary>
/// Composite lesson recorder capturing live desktop frames + overlay metadata + mic audio
/// into a session directory ready for Media Foundation MP4 export.
/// </summary>
public sealed class Mp4LessonRecorder : IDisposable, IAsyncDisposable
{
    private readonly IScreenCaptureService _capture;
    private readonly IAudioService _audio;
    private CancellationTokenSource? _cts;
    private Task? _captureLoop;
    private string? _sessionDir;
    private int _frameCount;

    public bool IsRecording => _cts is not null && !_cts.IsCancellationRequested;
    public int CapturedFrames => _frameCount;

    public Mp4LessonRecorder(IScreenCaptureService capture, IAudioService audio)
    {
        _capture = capture;
        _audio = audio;
    }

    public string StartRecording(string outputRootDir, int fps = 8)
    {
        if (IsRecording) throw new InvalidOperationException("Lesson recorder is already active.");
        Directory.CreateDirectory(outputRootDir);
        _sessionDir = Path.Combine(outputRootDir, $"lesson-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(_sessionDir);
        _frameCount = 0;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _audio.StartRecording();
        var intervalMs = Math.Max(40, 1000 / Math.Clamp(fps, 2, 30));
        _captureLoop = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var (jpegB64, _, _, _) = await _capture.CaptureScreenAsync(1280, token);
                    var bytes = Convert.FromBase64String(jpegB64);
                    var frameFile = Path.Combine(_sessionDir!, $"frame_{_frameCount:D5}.jpg");
                    await File.WriteAllBytesAsync(frameFile, bytes, token);
                    Interlocked.Increment(ref _frameCount);
                }
                catch (OperationCanceledException) { break; }
                catch { }
                // Cancelled delays are handled here instead of faulting the loop, and capture errors still pace the loop.
                try { await Task.Delay(intervalMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }, token);

        return _sessionDir;
    }

    public async Task<string> StopRecordingAsync()
    {
        if (_cts is null || _sessionDir is null) return string.Empty;
        _cts.Cancel();
        if (_captureLoop is not null)
        {
            try { await _captureLoop; } catch { }
        }
        var wav = _audio.StopRecordingWav();
        if (wav.Length > 0)
            await File.WriteAllBytesAsync(Path.Combine(_sessionDir, "audio.wav"), wav);

        var dir = _sessionDir;
        _cts.Dispose();
        _cts = null;
        _captureLoop = null;
        return dir;
    }

    /// <summary>
    /// Cancels the capture loop and releases the microphone. A still-running loop cannot be awaited
    /// synchronously, so it is observed and the CTS released once it has exited; use DisposeAsync to await it.
    /// </summary>
    public void Dispose()
    {
        var (cts, loop) = StopAudioAndDetach();
        if (cts is null) return;
        if (loop is null) { cts.Dispose(); return; }
        _ = loop.ContinueWith(
            t => { _ = t.Exception; cts.Dispose(); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Stops the recording and awaits the capture loop's exit before releasing the CTS.</summary>
    public async ValueTask DisposeAsync()
    {
        var (cts, loop) = StopAudioAndDetach();
        if (cts is null) return;
        if (loop is not null) { try { await loop; } catch { } }
        cts.Dispose();
    }

    private (CancellationTokenSource? Cts, Task? Loop) StopAudioAndDetach()
    {
        var cts = _cts;
        var loop = _captureLoop;
        _cts = null;
        _captureLoop = null;
        if (cts is null) return (null, null);
        try { cts.Cancel(); } catch { }
        try { _audio.StopRecordingWav(); } catch { }
        return (cts, loop);
    }
}
