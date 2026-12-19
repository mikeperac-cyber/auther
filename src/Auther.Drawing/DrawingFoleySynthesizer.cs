using NAudio.Wave;

namespace Auther.Drawing;

/// <summary>Synthesizes subtle organic felt-tip/paper drawing sound foley for animated strokes.</summary>
public sealed class DrawingFoleySynthesizer : IDisposable
{
    private readonly object _gate = new();
    private WaveOutEvent? _output;
    private WaveFileReader? _reader;
    private volatile bool _enabled = true;

    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    /// <summary>
    /// Plays one short scratch through a single reused WaveOutEvent: a new mark stops the previous scratch
    /// and takes over the device, so overlapping marks never stack playbacks and no thread-pool thread is
    /// parked for the duration (the finished reader is disposed on PlaybackStopped).
    /// </summary>
    public void PlayStrokeFoley(int durationMs = 260)
    {
        if (!_enabled) return;
        durationMs = Math.Clamp(durationMs, 80, 900);
        _ = Task.Run(() =>
        {
            try
            {
                var wav = SynthesizePaperScratchWav(durationMs);
                lock (_gate)
                {
                    _output ??= CreateOutput();
                    var previous = _reader;
                    _reader = null;
                    WaveFileReader? reader = null;
                    try
                    {
                        if (_output.PlaybackState != PlaybackState.Stopped) _output.Stop();
                        reader = new WaveFileReader(new MemoryStream(wav));
                        _output.Init(reader);
                        _reader = reader;
                    }
                    catch
                    {
                        // Device lost or re-init refused: drop the reader and output so the next mark starts clean.
                        reader?.Dispose();
                        TearDownOutput();
                        throw;
                    }
                    previous?.Dispose();
                    _output.Play();
                }
            }
            catch { }
        });
    }

    private WaveOutEvent CreateOutput()
    {
        var output = new WaveOutEvent();
        output.PlaybackStopped += (_, _) => Interlocked.Exchange(ref _reader, null)?.Dispose();
        return output;
    }

    public static byte[] SynthesizePaperScratchWav(int durationMs)
    {
        const int sampleRate = 22050;
        var sampleCount = (int)(sampleRate * (durationMs / 1000.0));
        var rng = new Random(durationMs * 37);
        using var ms = new MemoryStream();
        using (var writer = new WaveFileWriter(ms, new WaveFormat(sampleRate, 16, 1)))
        {
            float lp = 0f;
            for (var i = 0; i < sampleCount; i++)
            {
                var t = i / (float)sampleCount;
                var env = MathF.Sin(t * MathF.PI) * 0.045f;
                var noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                // Soft band-shaped felt-tip friction
                lp = lp * 0.78f + noise * 0.22f;
                var hp = noise - lp;
                writer.WriteSample(Math.Clamp(hp * env, -1f, 1f));
            }
        }
        return ms.ToArray();
    }

    /// <summary>Stops any playing scratch and releases the output device and reader.</summary>
    public void Dispose()
    {
        lock (_gate) TearDownOutput();
    }

    private void TearDownOutput()
    {
        try { if (_output is not null && _output.PlaybackState != PlaybackState.Stopped) _output.Stop(); } catch { }
        try { _reader?.Dispose(); } catch { }
        try { _output?.Dispose(); } catch { }
        _reader = null;
        _output = null;
    }
}
