using System.Text;
using System.Text.RegularExpressions;
using Auther.Contracts;
using Whisper.net;
using Whisper.net.Ggml;

namespace Auther.Platform;

/// <summary>
/// High-accuracy, low-latency local neural Speech-to-Text powered by Whisper.net (whisper.cpp AVX2).
/// Runs 100% offline with zero API keys, pre-warms into RAM on launch, trims silence, normalizes
/// quiet microphones, and transcribes natural speech in ~250-600ms on CPU.
/// </summary>
public sealed class LocalWhisperSttService : ILocalSttService
{
    private static readonly Regex ArtifactRegex = new(
        @"(\[(?:BLANK_AUDIO|SILENCE|MUSIC|APPLAUSE|LAUGHTER|NOISE|INAUDIBLE)\]|(?:\((?:music|silence|applause|laughter|sighs|coughing)\)))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly SemaphoreSlim _inferGate = new(1, 1);
    private WhisperFactory? _factory;
    private string? _loadedModelKey;
    private volatile bool _isReady;
    private string _status = "Preparing Local Whisper Neural STT...";

    public event EventHandler<string>? StatusChanged;
    public string Status => _status;
    public bool IsReady => _isReady;

    private void SetStatus(string status)
    {
        _status = status;
        StatusChanged?.Invoke(this, status);
    }

    public static string GetModelsDir()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Auther",
            "models");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public async Task WarmupAsync(string language = "en", CancellationToken ct = default)
    {
        var useEnglishOnly = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase);
        var modelKey = useEnglishOnly ? "ggml-base.en-q5_1.bin" : "ggml-base-q5_1.bin";
        if (_isReady && _factory is not null && string.Equals(_loadedModelKey, modelKey, StringComparison.OrdinalIgnoreCase))
            return;

        await _initGate.WaitAsync(ct);
        try
        {
            if (_isReady && _factory is not null && string.Equals(_loadedModelKey, modelKey, StringComparison.OrdinalIgnoreCase))
                return;

            var modelPath = Path.Combine(GetModelsDir(), modelKey);
            if (!File.Exists(modelPath) || new FileInfo(modelPath).Length < 20_000_000)
            {
                var ggmlType = useEnglishOnly ? GgmlType.BaseEn : GgmlType.Base;
                SetStatus($"Downloading Local Whisper {(useEnglishOnly ? "base.en" : "base")} neural model (~57 MB, one-time)...");
                var tempPath = modelPath + ".downloading";
                using (var modelStream = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(ggmlType, QuantizationType.Q5_1, ct))
                using (var fs = File.Create(tempPath))
                {
                    await modelStream.CopyToAsync(fs, ct);
                }
                if (File.Exists(modelPath)) File.Delete(modelPath);
                File.Move(tempPath, modelPath);
            }

            SetStatus("Loading Whisper neural recognizer into RAM...");
            var prev = _factory;
            _factory = await Task.Run(() => WhisperFactory.FromPath(modelPath), ct);
            _loadedModelKey = modelKey;
            _isReady = true;
            SetStatus($"Local Whisper ({(useEnglishOnly ? "base.en" : "multilingual")}) ready · offline & fast");

            // A transcription that took the gate before the swap may still be running on the previous
            // factory: retire it only once no inference can be using it (this method never holds the
            // inference gate itself, so the wait cannot deadlock).
            if (prev is not null)
                await DisposeAfterInferenceAsync(prev, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            SetStatus($"Whisper STT init fallback ({ex.Message})");
        }
        finally
        {
            _initGate.Release();
        }
    }

    public async Task<string> TranscribeWavAsync(
        byte[] wavBytes,
        string language = "en",
        string? prompt = null,
        CancellationToken ct = default)
    {
        if (wavBytes.Length < 1024) return string.Empty;

        var samples = ExtractAndCleanPcm16k(wavBytes);
        if (samples.Length < 2400) // < 150ms of actual speech after silence trimming
            return string.Empty;

        await WarmupAsync(language, ct);
        if (_factory is null) return string.Empty;

        await _inferGate.WaitAsync(ct);
        try
        {
            var lang = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim().ToLowerInvariant();
            var threads = Math.Clamp(Environment.ProcessorCount - 1, 2, 8);
            var builder = _factory.CreateBuilder()
                .WithThreads(threads)
                .WithNoContext()
                .WithTemperature(0f)
                .WithNoSpeechThreshold(0.55f);

            if (lang == "auto")
                builder = builder.WithLanguageDetection();
            else
                builder = builder.WithLanguage(lang);

            if (!string.IsNullOrWhiteSpace(prompt))
                builder = builder.WithPrompt(prompt);

            using var processor = builder.Build();
            var sb = new StringBuilder();
            await foreach (var seg in processor.ProcessAsync(samples, ct))
            {
                var piece = CleanWhisperSegment(seg.Text);
                if (!string.IsNullOrWhiteSpace(piece))
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(piece);
                }
            }
            return sb.ToString().Trim();
        }
        catch (OperationCanceledException)
        {
            return string.Empty;
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            _inferGate.Release();
        }
    }

    /// <summary>
    /// Extracts 16kHz mono float samples from a PCM WAV buffer, trims leading/trailing silence
    /// (dramatically reducing Whisper latency and eliminating silence hallucinations),
    /// and applies gentle peak auto-gain for quiet laptop microphones.
    /// </summary>
    public static float[] ExtractAndCleanPcm16k(byte[] wavBytes)
    {
        var dataStart = FindWavDataOffset(wavBytes, out var dataLen);
        if (dataStart < 0 || dataLen < 320) return [];

        var sampleCount = Math.Min(dataLen, wavBytes.Length - dataStart) / 2;
        if (sampleCount <= 0) return [];

        var raw = new float[sampleCount];
        float peak = 0f;
        for (var i = 0; i < sampleCount; i++)
        {
            short s = (short)(wavBytes[dataStart + i * 2] | (wavBytes[dataStart + i * 2 + 1] << 8));
            var v = s / 32768f;
            raw[i] = v;
            var abs = MathF.Abs(v);
            if (abs > peak) peak = abs;
        }

        // Reject pure digital silence / ultra-quiet floor noise
        if (peak < 0.008f) return [];

        // Trim leading & trailing silence using 20ms (320 sample) RMS frames, keeping 200ms margin
        const int frameSize = 320;
        const int marginSamples = 3200; // 200ms @ 16kHz
        var silenceGate = MathF.Max(0.006f, peak * 0.08f);

        int firstSpeech = -1;
        int lastSpeech = -1;
        for (var offset = 0; offset + frameSize <= sampleCount; offset += frameSize)
        {
            double sumSq = 0;
            for (var j = 0; j < frameSize; j++)
            {
                var v = raw[offset + j];
                sumSq += v * v;
            }
            var rms = (float)Math.Sqrt(sumSq / frameSize);
            if (rms >= silenceGate)
            {
                if (firstSpeech < 0) firstSpeech = offset;
                lastSpeech = offset + frameSize;
            }
        }

        if (firstSpeech < 0 || lastSpeech <= firstSpeech) return [];

        var start = Math.Max(0, firstSpeech - marginSamples);
        var end = Math.Min(sampleCount, lastSpeech + marginSamples);
        var trimmedLen = end - start;
        var trimmed = new float[trimmedLen];

        // Gentle auto-gain boost for quiet mics (target peak ~0.78, capped at 8x boost)
        var gain = peak < 0.72f ? MathF.Min(8.0f, 0.78f / MathF.Max(peak, 0.01f)) : 1.0f;
        for (var i = 0; i < trimmedLen; i++)
            trimmed[i] = Math.Clamp(raw[start + i] * gain, -1f, 1f);

        return trimmed;
    }

    public static string CleanWhisperSegment(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var cleaned = ArtifactRegex.Replace(text, " ");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        return cleaned;
    }

    private static int FindWavDataOffset(byte[] wav, out int dataLength)
    {
        dataLength = 0;
        if (wav.Length < 44) return -1;
        // Standard RIFF/WAVE chunk scan
        if (wav[0] == (byte)'R' && wav[1] == (byte)'I' && wav[2] == (byte)'F' && wav[3] == (byte)'F')
        {
            var pos = 12;
            while (pos + 8 <= wav.Length)
            {
                var chunkLen = BitConverter.ToInt32(wav, pos + 4);
                if (wav[pos] == (byte)'d' && wav[pos + 1] == (byte)'a' && wav[pos + 2] == (byte)'t' && wav[pos + 3] == (byte)'a')
                {
                    dataLength = Math.Max(0, Math.Min(chunkLen, wav.Length - (pos + 8)));
                    return pos + 8;
                }
                pos += 8 + Math.Max(0, chunkLen);
                if ((chunkLen & 1) == 1) pos++;
            }
        }
        // Fallback: raw 16kHz PCM
        dataLength = wav.Length;
        return 0;
    }

    public void Dispose()
    {
        // Never pull a factory out from under a running transcription; if the gate cannot be taken
        // in time, the native memory simply stays until the process exits.
        if (_inferGate.Wait(TimeSpan.FromSeconds(2)))
        {
            try { _factory?.Dispose(); }
            finally { _inferGate.Release(); }
        }
        _initGate.Dispose();
        _inferGate.Dispose();
    }

    private async Task DisposeAfterInferenceAsync(WhisperFactory factory, CancellationToken ct)
    {
        await _inferGate.WaitAsync(ct);
        try { factory.Dispose(); }
        finally { _inferGate.Release(); }
    }
}
