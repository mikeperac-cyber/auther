using System.Diagnostics;
using System.Net.Http.Headers;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Auther.Contracts;
using KokoroSharp;
using KokoroSharp.Core;
using KokoroSharp.Processing;
using NAudio.Wave;
using WinRtSpeech = Windows.Media.SpeechSynthesis;

namespace Auther.Platform;

/// <summary>
/// Studio-grade WASAPI audio + multi-engine neural TTS service:
/// 1. Kokoro-82M Local Neural (default, 14 studio voices, 100% offline/free via ONNX)
/// 2. ElevenLabs Ultra-Realistic Neural (Flash v2.5 / Multilingual v2, BYOK)
/// 3. OpenAI / Local OpenAI-Compatible Neural (gpt-4o-mini-tts, tts-1-hd, Kokoro-FastAPI)
/// 4. Windows OneCore / SAPI5 instant system fallback
/// </summary>
public sealed class WasapiAudioService : IAudioService
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly SpeechSynthesizer _sapiFallback = new();
    private readonly WinRtSpeech.SpeechSynthesizer? _winRtSynth;
    private readonly object _recLock = new();
    private readonly object _ttsLock = new();
    private readonly SemaphoreSlim _kokoroInitGate = new(1, 1);
    private readonly SemaphoreSlim _kokoroInferGate = new(1, 1);
    private readonly Channel<(string Text, AudioConfig Config, string? ApiKey, long Generation)> _speechQueue =
        Channel.CreateUnbounded<(string, AudioConfig, string?, long)>();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Task _queueWorker;

    private KokoroWavSynthesizer? _kokoroSynth;
    private bool _kokoroVoicesLoaded;
    private volatile bool _isLocalNeuralReady;
    private string _voiceEngineStatus = "Preparing Kokoro-82M Studio Neural...";

    private WaveInEvent? _waveIn;
    private MemoryStream? _pcmStream;
    private WaveFileWriter? _wavWriter;
    private WaveOutEvent? _activeTtsOut;
    private CancellationTokenSource? _currentUtteranceCts;
    private long _speechGeneration;

    public event EventHandler<float>? MicLevelChanged;
    public event EventHandler<bool>? SpeakingStateChanged;
    public event EventHandler<string>? UtteranceStarted;
    public event EventHandler<string>? VoiceEngineStatusChanged;

    public string VoiceEngineStatus => _voiceEngineStatus;
    public bool IsLocalNeuralReady => _isLocalNeuralReady;
    public int InputDeviceIndex { get; set; } = 0;
    public int OutputDeviceIndex { get; set; } = -1;
    // A device that was unplugged since it was chosen falls back to the Windows default.
    private int OutputDevice => OutputDeviceIndex >= 0 && OutputDeviceIndex < WaveOut.DeviceCount ? OutputDeviceIndex : -1;

    public WasapiAudioService()
    {
        try
        {
            _winRtSynth = new WinRtSpeech.SpeechSynthesizer();
            SelectBestWinRtVoice(_winRtSynth, null);
        }
        catch { _winRtSynth = null; }

        _sapiFallback.SetOutputToDefaultAudioDevice();
        _sapiFallback.Rate = 1;
        _sapiFallback.Volume = 100;
        SelectBestSapiVoice(null);

        _queueWorker = Task.Run(() => RunSpeechQueueAsync(_disposeCts.Token));
    }

    private void SetEngineStatus(string status)
    {
        _voiceEngineStatus = status;
        VoiceEngineStatusChanged?.Invoke(this, status);
    }

    public static string GetKokoroModelsDir()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Auther",
            "models");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public async Task WarmupLocalNeuralAsync(CancellationToken ct = default)
    {
        if (_isLocalNeuralReady && _kokoroSynth is not null) return;

        await _kokoroInitGate.WaitAsync(ct);
        try
        {
            if (_isLocalNeuralReady && _kokoroSynth is not null) return;

            EnsureKokoroVoicesLoaded();

            var modelsDir = GetKokoroModelsDir();
            var localFp16 = Path.Combine(modelsDir, "kokoro-quant.onnx");
            var legacyFp16 = Path.Combine(modelsDir, "kokoro-v1.0.fp16.onnx");
            var existingPath = File.Exists(localFp16) ? localFp16
                : File.Exists(legacyFp16) ? legacyFp16
                : Directory.EnumerateFiles(modelsDir, "*.onnx").FirstOrDefault();

            if (existingPath is null)
            {
                SetEngineStatus("Downloading Kokoro-82M Studio Neural voice model (~160 MB, one-time)...");
                var prevCwd = Environment.CurrentDirectory;
                try
                {
                    Environment.CurrentDirectory = modelsDir;
                    var downloaded = await KokoroLoader.DownloadModelAsync(KModel.float16, progress =>
                    {
                        var pct = (int)Math.Clamp(progress * 100f, 0f, 100f);
                        SetEngineStatus($"Downloading Kokoro-82M Studio Neural... {pct}%");
                    });
                    existingPath = Path.IsPathRooted(downloaded) ? downloaded : Path.Combine(modelsDir, downloaded);
                }
                finally
                {
                    try { Environment.CurrentDirectory = prevCwd; } catch { }
                }
            }

            if (string.IsNullOrWhiteSpace(existingPath) || !File.Exists(existingPath))
            {
                SetEngineStatus("Kokoro model unavailable — using system voice fallback.");
                return;
            }

            SetEngineStatus("Loading Kokoro-82M Studio Neural into memory...");
            _kokoroSynth = await Task.Run(() => KokoroWavSynthesizer.LoadModel(existingPath), ct);
            _isLocalNeuralReady = true;
            SetEngineStatus($"Kokoro-82M Studio Neural ready · {VoiceCatalog.KokoroVoices.Count} local voices");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            SetEngineStatus($"Local neural init fallback ({ex.Message})");
        }
        finally
        {
            _kokoroInitGate.Release();
        }
    }

    private void EnsureKokoroVoicesLoaded()
    {
        if (_kokoroVoicesLoaded) return;
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "voices"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "voices"),
            "voices"
        };
        foreach (var dir in candidates)
        {
            if (Directory.Exists(dir))
            {
                KokoroVoiceManager.LoadVoicesFromPath(dir);
                _kokoroVoicesLoaded = true;
                return;
            }
        }
    }

    private KokoroVoice? ResolveKokoroVoice(string? voiceId)
    {
        EnsureKokoroVoicesLoaded();
        var id = string.IsNullOrWhiteSpace(voiceId) ? "af_heart" : voiceId.Trim();
        try
        {
            if (id.Equals("blend:heart+bella", StringComparison.OrdinalIgnoreCase))
            {
                var a = KokoroVoiceManager.GetVoice("af_heart");
                var b = KokoroVoiceManager.GetVoice("af_bella");
                return KokoroVoiceManager.MixWith(a, b, 0.65f, 0.35f);
            }
            if (id.Equals("blend:michael+george", StringComparison.OrdinalIgnoreCase))
            {
                var a = KokoroVoiceManager.GetVoice("am_michael");
                var b = KokoroVoiceManager.GetVoice("bm_george");
                return KokoroVoiceManager.MixWith(a, b, 0.60f, 0.40f);
            }
            return KokoroVoiceManager.GetVoice(id);
        }
        catch
        {
            try { return KokoroVoiceManager.GetVoice("af_heart"); }
            catch { return KokoroVoiceManager.Voices.FirstOrDefault(); }
        }
    }

    public IReadOnlyList<string> GetInstalledVoiceNames()
    {
        var names = new List<string>();
        try
        {
            foreach (var v in WinRtSpeech.SpeechSynthesizer.AllVoices)
                names.Add(v.DisplayName);
        }
        catch { }

        if (names.Count == 0)
        {
            try
            {
                foreach (var v in _sapiFallback.GetInstalledVoices().Where(v => v.Enabled))
                    names.Add(v.VoiceInfo.Name);
            }
            catch { }
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void StartRecording()
    {
        lock (_recLock)
        {
            StopRecordingInternal();
            _pcmStream = new MemoryStream();
            var format = new WaveFormat(16000, 16, 1);
            _wavWriter = new WaveFileWriter(_pcmStream, format);
            var devCount = WaveInEvent.DeviceCount;
            var devNum = devCount > 0 ? Math.Clamp(InputDeviceIndex, 0, devCount - 1) : 0;
            _waveIn = new WaveInEvent { DeviceNumber = devNum, WaveFormat = format, BufferMilliseconds = 32 };
            _waveIn.DataAvailable += (_, e) =>
            {
                lock (_recLock)
                {
                    _wavWriter?.Write(e.Buffer, 0, e.BytesRecorded);
                }
                var rms = ComputeRms16Bit(e.Buffer, e.BytesRecorded);
                MicLevelChanged?.Invoke(this, rms);
            };
            _waveIn.StartRecording();
        }
    }

    public byte[] StopRecordingWav()
    {
        lock (_recLock)
        {
            return StopRecordingInternal();
        }
    }

    public async Task<byte[]> CaptureSpeechWavAsync(AudioConfig config, CancellationToken ct = default)
    {
        var silenceElapsedMs = 0;
        var heardSpeech = false;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnLevel(object? _, float rms)
        {
            if (rms >= config.VadSilenceThreshold)
            {
                heardSpeech = true;
                silenceElapsedMs = 0;
            }
            else if (heardSpeech)
            {
                silenceElapsedMs += 32;
                if (silenceElapsedMs >= config.VadSilenceDurationMs)
                    tcs.TrySetResult(true);
            }
        }

        MicLevelChanged += OnLevel;
        StartRecording();
        try
        {
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            var timeout = Task.Delay(TimeSpan.FromSeconds(22), ct);
            await Task.WhenAny(tcs.Task, timeout);
            return StopRecordingWav();
        }
        finally
        {
            MicLevelChanged -= OnLevel;
            StopRecordingWav();
        }
    }

    public void EnqueueSpeech(string sentence, AudioConfig config, string? apiKey = null)
    {
        if (string.IsNullOrWhiteSpace(sentence)) return;
        var gen = Interlocked.Read(ref _speechGeneration);
        _speechQueue.Writer.TryWrite((sentence.Trim(), config, apiKey, gen));
    }

    public async Task SpeakAsync(string text, AudioConfig config, string? apiKey = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        StopSpeaking();
        var gen = Interlocked.Read(ref _speechGeneration);
        await SpeakSingleUtteranceAsync(text.Trim(), config, apiKey, gen, ct);
    }

    public void StopSpeaking()
    {
        Interlocked.Increment(ref _speechGeneration);
        lock (_ttsLock)
        {
            try { _currentUtteranceCts?.Cancel(); } catch { }
            try { _sapiFallback.SpeakAsyncCancelAll(); } catch { }
            try { _activeTtsOut?.Stop(); } catch { }
        }
        SpeakingStateChanged?.Invoke(this, false);
    }

    private async Task RunSpeechQueueAsync(CancellationToken ct)
    {
        // Lookahead pipeline: while item N is playing, item N+1 is already being synthesized,
        // so there is no dead air between sentences.
        var pending = ReadAndSynthesizeAsync(ct);
        while (true)
        {
            var current = await pending;
            if (current is null) break;
            pending = ReadAndSynthesizeAsync(ct);
            await PlayDequeuedItemAsync(current.Value.Item, current.Value.Synth, ct);
        }
    }

    private async Task<((string Text, AudioConfig Config, string? ApiKey, long Generation) Item, Task<SynthesizedAudio?> Synth)?> ReadAndSynthesizeAsync(CancellationToken ct)
    {
        (string Text, AudioConfig Config, string? ApiKey, long Generation) item;
        try
        {
            item = await _speechQueue.Reader.ReadAsync(ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (ChannelClosedException) { return null; }
        if (item.Generation != Interlocked.Read(ref _speechGeneration))
            return await ReadAndSynthesizeAsync(ct);
        var synth = TrySynthesizeBytesAsync(item.Text, item.Config, item.ApiKey, ct);
        return (item, synth);
    }

    private async Task PlayDequeuedItemAsync(
        (string Text, AudioConfig Config, string? ApiKey, long Generation) item,
        Task<SynthesizedAudio?> synthTask,
        CancellationToken outerCt)
    {
        if (item.Generation != Interlocked.Read(ref _speechGeneration)) return;

        CancellationTokenSource? linked = null;
        lock (_ttsLock)
        {
            var prev = _currentUtteranceCts;
            _currentUtteranceCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt, _disposeCts.Token);
            linked = _currentUtteranceCts;
            try { prev?.Cancel(); } catch { }
        }
        var ct = linked.Token;

        SpeakingStateChanged?.Invoke(this, true);
        UtteranceStarted?.Invoke(this, item.Text);
        try
        {
            await PlayOrSpeakAsync(item.Text, item.Config, ct, synthTask);
        }
        catch (OperationCanceledException)
        {
            // Cleanly interrupted by StopSpeaking(), Esc, or a newer SpeakAsync call
        }
        catch
        {
            // Never allow transient audio device errors to crash the desktop host
        }
        finally
        {
            lock (_ttsLock)
            {
                if (ReferenceEquals(_currentUtteranceCts, linked))
                    _currentUtteranceCts = null;
            }
            try { linked?.Dispose(); } catch { }
            if (!_speechQueue.Reader.TryPeek(out var next) || next.Generation != Interlocked.Read(ref _speechGeneration))
                SpeakingStateChanged?.Invoke(this, false);
        }
    }

    private sealed record SynthesizedAudio(byte[] Bytes, bool IsMp3, int RawSampleRate = 24000);

    /// <summary>Tries every byte-producing backend in priority order; null means fall back to SAPI.</summary>
    private async Task<SynthesizedAudio?> TrySynthesizeBytesAsync(string text, AudioConfig config, string? apiKey, CancellationToken ct)
    {
        // 1. ElevenLabs Ultra-Realistic Cloud Neural (BYOK)
        if (config.TtsBackend == TtsBackend.ElevenLabs && !string.IsNullOrWhiteSpace(apiKey))
        {
            var r = await TryFetchElevenLabsAsync(text, config, apiKey, ct);
            if (r is not null) return r;
        }

        // 2. OpenAI / Local OpenAI-Compatible Neural (/v1/audio/speech)
        if (config.TtsBackend == TtsBackend.OpenAiCompatible && !string.IsNullOrWhiteSpace(config.TtsBaseUrl))
        {
            var isLocal = config.TtsBaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) ||
                          config.TtsBaseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);
            if (isLocal || !string.IsNullOrWhiteSpace(apiKey))
            {
                // Alibaba Cloud Model Studio (DashScope, incl. Singapore/ap-southeast-1) exposes TTS
                // through its native SpeechSynthesizer API, not /audio/speech.
                var isDashScope = config.TtsBaseUrl.Contains("aliyuncs.com", StringComparison.OrdinalIgnoreCase) ||
                                  config.TtsBaseUrl.Contains("dashscope", StringComparison.OrdinalIgnoreCase) ||
                                  config.TtsBaseUrl.Contains("qwencloudapi.com", StringComparison.OrdinalIgnoreCase) ||
                                  config.TtsBaseUrl.Contains("maas.", StringComparison.OrdinalIgnoreCase);
                if (isDashScope && !isLocal)
                {
                    var r = await TryFetchDashScopeTtsAsync(text, config, apiKey, ct);
                    if (r is not null) return r;
                }

                var r2 = await TryFetchOpenAiCompatibleAsync(text, config, apiKey, ct);
                if (r2 is not null) return r2;
            }
        }

        // 2.5 Microsoft Edge Neural TTS (free, fast, studio voices via edge-tts CLI)
        if (config.TtsBackend == TtsBackend.EdgeNeural)
        {
            var r = await TryFetchEdgeTtsAsync(text, config, ct);
            if (r is not null) return r;
        }

        // 3. Kokoro-82M Studio Local Neural (default & high-quality fallback for cloud backends)
        if (config.TtsBackend != TtsBackend.WindowsSpeech)
        {
            var r = await TryFetchKokoroAsync(text, config, ct);
            if (r is not null) return r;
        }

        if (ct.IsCancellationRequested) return null;

        // 4. Windows OneCore WinRT synthesis → WAV bytes
        if (_winRtSynth is not null)
        {
            try
            {
                SelectBestWinRtVoice(_winRtSynth, config.LocalVoiceName);
                _winRtSynth.Options.SpeakingRate = Math.Clamp(config.SpeechRate, 0.7, 1.6);
                using var synthStream = await _winRtSynth.SynthesizeTextToStreamAsync(text).AsTask(ct);
                var wavBytes = new byte[synthStream.Size];
                using (var netStream = synthStream.AsStreamForRead())
                {
                    var read = 0;
                    while (read < wavBytes.Length)
                    {
                        var n = await netStream.ReadAsync(wavBytes.AsMemory(read, wavBytes.Length - read), ct);
                        if (n == 0) break;
                        read += n;
                    }
                }
                return new SynthesizedAudio(wavBytes, IsMp3: false);
            }
            catch (OperationCanceledException) { return null; }
            catch { }
        }

        return null;
    }

    /// <summary>Plays pre-synthesized audio, or falls back to direct SAPI speech when synthesis produced nothing.</summary>
    private async Task PlayOrSpeakAsync(string text, AudioConfig config, CancellationToken ct, Task<SynthesizedAudio?> synthTask)
    {
        SynthesizedAudio? audio = null;
        try { audio = await synthTask; }
        catch (OperationCanceledException) { return; }
        catch { }

        if (audio is not null && !ct.IsCancellationRequested)
        {
            await PlayAudioBytesAsync(audio.Bytes, audio.IsMp3, ct, audio.RawSampleRate);
            return;
        }

        if (ct.IsCancellationRequested) return;

        // Final fallback: SAPI5
        await Task.Run(() =>
        {
            if (ct.IsCancellationRequested) return;
            SelectBestSapiVoice(config.LocalVoiceName);
            _sapiFallback.Rate = (int)Math.Clamp(Math.Round((config.SpeechRate - 1.0) * 6.0), -3, 5);
            _sapiFallback.Speak(text);
        }, ct);
    }

    private async Task SpeakSingleUtteranceAsync(string text, AudioConfig config, string? apiKey, long generation, CancellationToken outerCt)
    {
        if (generation != Interlocked.Read(ref _speechGeneration)) return;

        CancellationTokenSource? linked = null;
        lock (_ttsLock)
        {
            var prev = _currentUtteranceCts;
            _currentUtteranceCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt, _disposeCts.Token);
            linked = _currentUtteranceCts;
            try { prev?.Cancel(); } catch { }
        }
        var ct = linked.Token;

        SpeakingStateChanged?.Invoke(this, true);
        UtteranceStarted?.Invoke(this, text);
        try
        {
            await PlayOrSpeakAsync(text, config, ct,
                TrySynthesizeBytesAsync(text, config, apiKey, ct));
        }
        catch (OperationCanceledException)
        {
            // Cleanly interrupted by StopSpeaking(), Esc, or a newer SpeakAsync call — never throw 0x800704C7 into WinUI async void!
        }
        catch
        {
            // Never allow transient audio device errors to crash the desktop host
        }
        finally
        {
            lock (_ttsLock)
            {
                if (ReferenceEquals(_currentUtteranceCts, linked))
                    _currentUtteranceCts = null;
            }
            try { linked?.Dispose(); } catch { }
            if (!_speechQueue.Reader.TryPeek(out var next) || next.Generation != Interlocked.Read(ref _speechGeneration))
                SpeakingStateChanged?.Invoke(this, false);
        }
    }

    private async Task<SynthesizedAudio?> TryFetchKokoroAsync(string text, AudioConfig config, CancellationToken ct)
    {
        try
        {
            if (!_isLocalNeuralReady || _kokoroSynth is null)
            {
                // If already downloaded on disk, load immediately; otherwise trigger background download
                var modelsDir = GetKokoroModelsDir();
                if (Directory.EnumerateFiles(modelsDir, "*.onnx").Any())
                    await WarmupLocalNeuralAsync(ct);
                else
                {
                    _ = Task.Run(() => WarmupLocalNeuralAsync(_disposeCts.Token));
                    return null;
                }
            }

            if (_kokoroSynth is null) return null;

            var voice = ResolveKokoroVoice(config.KokoroVoiceId);
            if (voice is null) return null;

            var pipeline = new KokoroTTSPipelineConfig
            {
                Speed = (float)Math.Clamp(config.SpeechRate, 0.72, 1.48),
                PreprocessText = true
            };

            byte[] audioBytes;
            await _kokoroInferGate.WaitAsync(ct);
            try
            {
                audioBytes = await _kokoroSynth.SynthesizeAsync(text, voice, pipeline);
            }
            finally
            {
                _kokoroInferGate.Release();
            }

            if (ct.IsCancellationRequested || audioBytes.Length == 0) return null;
            return new SynthesizedAudio(audioBytes, IsMp3: false);
        }
        catch when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<SynthesizedAudio?> TryFetchElevenLabsAsync(string text, AudioConfig config, string apiKey, CancellationToken ct)
    {
        try
        {
            var voiceId = string.IsNullOrWhiteSpace(config.ElevenLabsVoiceId) ? "9BWtsMINqrJLrRacOk9x" : config.ElevenLabsVoiceId.Trim();
            var modelId = string.IsNullOrWhiteSpace(config.ElevenLabsModel) ? "eleven_flash_v2_5" : config.ElevenLabsModel.Trim();
            var url = $"https://api.elevenlabs.io/v1/text-to-speech/{Uri.EscapeDataString(voiceId)}?output_format=mp3_44100_128";

            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Add("xi-api-key", apiKey.Trim());
            var payload = JsonSerializer.Serialize(new
            {
                text,
                model_id = modelId,
                voice_settings = new
                {
                    stability = 0.48,
                    similarity_boost = 0.78,
                    style = 0.22,
                    use_speaker_boost = true,
                    speed = Math.Clamp(config.SpeechRate, 0.75, 1.25)
                }
            });
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var mp3Bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            return mp3Bytes.Length == 0 ? null : new SynthesizedAudio(mp3Bytes, IsMp3: true);
        }
        catch when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<SynthesizedAudio?> TryFetchOpenAiCompatibleAsync(string text, AudioConfig config, string? apiKey, CancellationToken ct)
    {
        try
        {
            var url = config.TtsBaseUrl.TrimEnd('/') + "/audio/speech";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

            var body = new Dictionary<string, object>
            {
                ["model"] = string.IsNullOrWhiteSpace(config.TtsModel) ? "gpt-4o-mini-tts" : config.TtsModel.Trim(),
                ["voice"] = string.IsNullOrWhiteSpace(config.TtsVoice) ? "coral" : config.TtsVoice.Trim(),
                ["input"] = text,
                ["speed"] = Math.Clamp(config.SpeechRate, 0.70, 1.50),
                ["response_format"] = "mp3"
            };
            if (config.TtsModel.Contains("gpt-4o-mini-tts", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(config.VoiceStylePrompt))
            {
                body["instructions"] = config.VoiceStylePrompt;
            }

            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var mp3Bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            return mp3Bytes.Length == 0 ? null : new SynthesizedAudio(mp3Bytes, IsMp3: true);
        }
        catch when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Alibaba Cloud Model Studio TTS via POST {origin}/api/v1/services/audio/tts/SpeechSynthesizer.</summary>
    private async Task<SynthesizedAudio?> TryFetchDashScopeTtsAsync(string text, AudioConfig config, string? apiKey, CancellationToken ct)
    {
        try
        {
            if (!Uri.TryCreate(config.TtsBaseUrl.Trim(), UriKind.Absolute, out var baseUri)) return null;
            var url = $"{baseUri.Scheme}://{baseUri.Authority}/api/v1/services/audio/tts/SpeechSynthesizer";

            var model = config.TtsModel.Trim();
            if (model.Length == 0 || model is "gpt-4o-mini-tts" or "tts-1" or "tts-1-hd")
                model = "cosyvoice-v3-flash";

            var voice = config.TtsVoice.Trim();
            if (voice.Length == 0 || voice is "coral" or "alloy" or "echo" or "fable" or "onyx" or "nova" or "shimmer")
                voice = "longwan";

            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (apiKey ?? string.Empty).Trim());
            req.Headers.Add("X-DashScope-Async", "disable");
            var payload = JsonSerializer.Serialize(new
            {
                model,
                input = new { text, voice, format = "mp3" }
            });
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("output", out var output) ||
                !output.TryGetProperty("audio", out var audioEl) ||
                !audioEl.TryGetProperty("url", out var urlEl))
                return null;
            var audioUrl = urlEl.GetString();
            if (string.IsNullOrWhiteSpace(audioUrl)) return null;

            using var audioResp = await _http.GetAsync(audioUrl, ct);
            if (!audioResp.IsSuccessStatusCode) return null;
            var mp3Bytes = await audioResp.Content.ReadAsByteArrayAsync(ct);
            return mp3Bytes.Length == 0 ? null : new SynthesizedAudio(mp3Bytes, IsMp3: true);
        }
        catch when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private string? _edgeTtsExe;
    private bool _edgeTtsProbed;

    /// <summary>Locates the edge-tts CLI once: prefers `uvx edge-tts`, falls back to `edge-tts`/`python -m edge_tts`.</summary>
    private string? ResolveEdgeTtsCommand()
    {
        if (_edgeTtsProbed) return _edgeTtsExe;
        _edgeTtsProbed = true;
        foreach (var candidate in new[] { "uvx", "edge-tts" })
        {
            try
            {
                var psi = new ProcessStartInfo(candidate, "--version")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p is null) continue;
                if (p.WaitForExit(5000) && p.ExitCode == 0)
                {
                    _edgeTtsExe = candidate;
                    return _edgeTtsExe;
                }
            }
            catch { }
        }
        // Last resort: python -m edge_tts (pip-installed edge-tts package)
        try
        {
            var psi = new ProcessStartInfo("python", "-m edge_tts --version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is not null && p.WaitForExit(8000) && p.ExitCode == 0)
                _edgeTtsExe = "python:-m edge_tts";
        }
        catch { }
        return _edgeTtsExe;
    }

    private async Task<SynthesizedAudio?> TryFetchEdgeTtsAsync(string text, AudioConfig config, CancellationToken ct)
    {
        var cmd = ResolveEdgeTtsCommand();
        if (cmd is null) return null;
        var inFile = Path.Combine(Path.GetTempPath(), $"auther-tts-{Guid.NewGuid():N}.txt");
        var outFile = Path.Combine(Path.GetTempPath(), $"auther-tts-{Guid.NewGuid():N}.mp3");
        try
        {
            await File.WriteAllTextAsync(inFile, text, ct);
            var voice = string.IsNullOrWhiteSpace(config.EdgeVoiceId) ? "en-US-AvaNeural" : config.EdgeVoiceId.Trim();
            var ratePct = (int)Math.Round((Math.Clamp(config.SpeechRate, 0.75, 1.45) - 1.0) * 100);
            var rateArg = ratePct >= 0 ? $"+{ratePct}%" : $"{ratePct}%";
            var args = cmd.StartsWith("python:", StringComparison.Ordinal)
                ? $"-m edge_tts --file \"{inFile}\" --write-media \"{outFile}\" --voice {voice} --rate={rateArg}"
                : $"edge-tts --file \"{inFile}\" --write-media \"{outFile}\" --voice {voice} --rate={rateArg}";
            var fileName = cmd.StartsWith("python:", StringComparison.Ordinal) ? "python" : cmd;
            var psi = new ProcessStartInfo(fileName, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            if (proc.ExitCode != 0 || !File.Exists(outFile)) return null;
            var mp3 = await File.ReadAllBytesAsync(outFile, ct);
            return mp3.Length == 0 ? null : new SynthesizedAudio(mp3, IsMp3: true);
        }
        catch when (!ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            try { File.Delete(inFile); } catch { }
            try { File.Delete(outFile); } catch { }
        }
    }

    private async Task PlayAudioBytesAsync(byte[] bytes, bool isMp3, CancellationToken ct, int defaultRawSampleRate = 24000)
    {
        if (bytes.Length == 0 || ct.IsCancellationRequested) return;
        using var ms = new MemoryStream(bytes);
        var isRiff = bytes.Length >= 4 && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F';
        using WaveStream reader = isMp3
            ? new Mp3FileReader(ms)
            : isRiff
                ? new WaveFileReader(ms)
                : new RawSourceWaveStream(ms, new WaveFormat(defaultRawSampleRate, 16, 1));

        using var output = new WaveOutEvent { DesiredLatency = 65, DeviceNumber = OutputDevice };
        lock (_ttsLock)
        {
            try { _activeTtsOut?.Stop(); } catch { }
            _activeTtsOut = output;
        }
        try
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlaybackStopped += (_, _) => done.TrySetResult(true);
            output.Init(reader);
            output.Play();
            using var reg = ct.Register(() =>
            {
                try { output.Stop(); } catch { }
                done.TrySetResult(false);
            });
            await done.Task;
        }
        finally
        {
            lock (_ttsLock)
            {
                if (ReferenceEquals(_activeTtsOut, output))
                    _activeTtsOut = null;
            }
        }
    }

    public void PlayChime(string chimeKind)
    {
        // (freq1, freq2, ms) for dual-tone earcons, or an arpeggio spec for multi-note stingers.
        byte[]? wav = chimeKind switch
        {
            "job_done" => SynthesizeArpeggioWav([523.25, 659.25, 783.99, 1046.5], 90),
            "job_failed" => SynthesizeArpeggioWav([392.0, 329.63, 261.63], 110),
            "approval" => SynthesizeArpeggioWav([880.0, 880.0], 80),
            "suggestion" => SynthesizeDualToneWav(987.77, 1318.51, 110),
            "pin" => SynthesizeDualToneWav(1567.98, 2093.0, 45),
            "wake" => SynthesizeDualToneWav(587.33, 880.0, 90),
            "dictation_start" => SynthesizeDualToneWav(523.25, 659.25, 65),
            "dictation_done" => SynthesizeDualToneWav(659.25, 783.99, 75),
            "shutter" => SynthesizeDualToneWav(1046.5, 783.99, 45),
            _ => SynthesizeDualToneWav(660.0, 660.0, 55)
        };
        if (wav is null) return;

        _ = Task.Run(() =>
        {
            try
            {
                using var msStream = new MemoryStream(wav);
                using var reader = new WaveFileReader(msStream);
                using var output = new WaveOutEvent { DeviceNumber = OutputDevice };
                output.Init(reader);
                output.Play();
                Thread.Sleep(EstimateDurationMs(wav) + 35);
            }
            catch { }
        });
    }

    private static int EstimateDurationMs(byte[] wav)
    {
        // 22050 Hz mono 16-bit = 44100 bytes/sec; header is 44 bytes.
        var dataBytes = Math.Max(0, wav.Length - 44);
        return (int)(dataBytes / 44100.0 * 1000.0);
    }

    private static byte[] SynthesizeArpeggioWav(double[] freqs, int noteMs)
    {
        const int sampleRate = 22050;
        var totalCount = freqs.Length * (int)(sampleRate * (noteMs / 1000.0));
        using var ms = new MemoryStream();
        using (var writer = new WaveFileWriter(ms, new WaveFormat(sampleRate, 16, 1)))
        {
            var noteCount = (int)(sampleRate * (noteMs / 1000.0));
            for (var i = 0; i < totalCount; i++)
            {
                var note = Math.Min(freqs.Length - 1, i / noteCount);
                var within = i % noteCount;
                var env = Math.Sin(Math.PI * within / noteCount);
                var sample = (short)(Math.Sin(2.0 * Math.PI * freqs[note] * i / sampleRate) * env * 0.16 * short.MaxValue);
                writer.WriteSample(sample / (float)short.MaxValue);
            }
        }
        return ms.ToArray();
    }

    private static void SelectBestWinRtVoice(WinRtSpeech.SpeechSynthesizer synth, string? requestedName)
    {
        var all = WinRtSpeech.SpeechSynthesizer.AllVoices;
        if (all.Count == 0) return;

        WinRtSpeech.VoiceInformation? pick = null;
        if (!string.IsNullOrWhiteSpace(requestedName))
            pick = all.FirstOrDefault(v => v.DisplayName.Equals(requestedName, StringComparison.OrdinalIgnoreCase));

        pick ??= all.FirstOrDefault(v => v.DisplayName.Contains("Natural", StringComparison.OrdinalIgnoreCase) && v.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(v => v.DisplayName.Contains("Aria", StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(v => v.DisplayName.Contains("Jenny", StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(v => v.DisplayName.Contains("Zira", StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(v => v.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            ?? all[0];

        if (pick is not null) synth.Voice = pick;
    }

    private void SelectBestSapiVoice(string? requestedName)
    {
        try
        {
            var voices = _sapiFallback.GetInstalledVoices().Where(v => v.Enabled).ToList();
            var pick = (!string.IsNullOrWhiteSpace(requestedName)
                ? voices.FirstOrDefault(v => v.VoiceInfo.Name.Equals(requestedName, StringComparison.OrdinalIgnoreCase))
                : null)
                ?? voices.FirstOrDefault(v => v.VoiceInfo.Name.Contains("Zira", StringComparison.OrdinalIgnoreCase))
                ?? voices.FirstOrDefault(v => v.VoiceInfo.Culture.TwoLetterISOLanguageName.Equals("en", StringComparison.OrdinalIgnoreCase));
            if (pick is not null) _sapiFallback.SelectVoice(pick.VoiceInfo.Name);
        }
        catch { }
    }

    private byte[] StopRecordingInternal()
    {
        if (_waveIn is null) return [];
        try
        {
            _waveIn.StopRecording();
            _waveIn.Dispose();
            _waveIn = null;
            _wavWriter?.Flush();
            _wavWriter?.Dispose();
            _wavWriter = null;
            var bytes = _pcmStream?.ToArray() ?? [];
            _pcmStream?.Dispose();
            _pcmStream = null;
            return bytes;
        }
        catch { return []; }
    }

    private static float ComputeRms16Bit(byte[] buffer, int bytesRecorded)
    {
        if (bytesRecorded < 2) return 0f;
        double sum = 0;
        var samples = bytesRecorded / 2;
        for (var i = 0; i < bytesRecorded - 1; i += 2)
        {
            short s = (short)(buffer[i] | (buffer[i + 1] << 8));
            var norm = s / 32768.0;
            sum += norm * norm;
        }
        return (float)Math.Sqrt(sum / samples);
    }

    private static byte[] SynthesizeDualToneWav(double f1, double f2, int durationMs)
    {
        const int sampleRate = 22050;
        var count = (int)(sampleRate * (durationMs / 1000.0));
        using var ms = new MemoryStream();
        using (var writer = new WaveFileWriter(ms, new WaveFormat(sampleRate, 16, 1)))
        {
            var half = count / 2;
            for (var i = 0; i < count; i++)
            {
                var freq = i < half ? f1 : f2;
                var env = Math.Sin(Math.PI * i / count);
                var sample = (short)(Math.Sin(2.0 * Math.PI * freq * i / sampleRate) * env * 0.16 * short.MaxValue);
                writer.WriteSample(sample / (float)short.MaxValue);
            }
        }
        return ms.ToArray();
    }

    public void Dispose()
    {
        _disposeCts.Cancel();
        StopSpeaking();
        StopRecordingWav();
        _winRtSynth?.Dispose();
        _sapiFallback.Dispose();
        _http.Dispose();
        _kokoroInitGate.Dispose();
        _kokoroInferGate.Dispose();
        _disposeCts.Dispose();
    }
}
