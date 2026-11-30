using NAudio.Wave;

namespace Auther.Drawing;

/// <summary>Synthesizes subtle organic felt-tip/paper drawing sound foley for animated strokes.</summary>
public sealed class DrawingFoleySynthesizer : IDisposable
{
    private volatile bool _enabled = true;

    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public void PlayStrokeFoley(int durationMs = 260)
    {
        if (!_enabled) return;
        durationMs = Math.Clamp(durationMs, 80, 900);
        _ = Task.Run(() =>
        {
            try
            {
                var wav = SynthesizePaperScratchWav(durationMs);
                using var ms = new MemoryStream(wav);
                using var reader = new WaveFileReader(ms);
                using var output = new WaveOutEvent();
                output.Init(reader);
                output.Play();
                Thread.Sleep(durationMs + 30);
            }
            catch { }
        });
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

    public void Dispose() { }
}
