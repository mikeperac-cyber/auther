using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Auther.Contracts;
using Auther.Core.Storage;

namespace Auther.Core.Dictation;

public enum DictationHotkeyState
{
    Idle,
    Holding,
    HandsFreeLatched
}

/// <summary>
/// Tap-vs-hold dictation hotkey state machine:
/// - Quick tap (&lt; 320ms) latches hands-free recording; second tap stops.
/// - Hold (&gt;= 320ms) records while held and stops immediately on key release.
/// </summary>
public sealed class DictationHotkeyStateMachine
{
    private readonly TimeSpan _tapThreshold;
    private DateTimeOffset _pressedAt;

    public DictationHotkeyState State { get; private set; } = DictationHotkeyState.Idle;

    public DictationHotkeyStateMachine(TimeSpan? tapThreshold = null)
    {
        _tapThreshold = tapThreshold ?? TimeSpan.FromMilliseconds(320);
    }

    public (bool StartRecording, bool StopRecording) OnKeyChanged(bool isDown, DateTimeOffset now)
    {
        if (isDown)
        {
            if (State == DictationHotkeyState.Idle)
            {
                _pressedAt = now;
                State = DictationHotkeyState.Holding;
                return (true, false);
            }
            if (State == DictationHotkeyState.HandsFreeLatched)
            {
                State = DictationHotkeyState.Idle;
                return (false, true);
            }
            return (false, false);
        }

        // Key up
        if (State == DictationHotkeyState.Holding)
        {
            var heldFor = now - _pressedAt;
            if (heldFor < _tapThreshold)
            {
                State = DictationHotkeyState.HandsFreeLatched;
                return (false, false);
            }
            State = DictationHotkeyState.Idle;
            return (false, true);
        }

        return (false, false);
    }
}

/// <summary>
/// Detects high-confidence manual corrections after dictated text is inserted
/// while ignoring unrelated deletions or multi-sentence rewrites.
/// </summary>
public static class DictationCorrectionDetector
{
    private static readonly Regex TokenRegex = new(@"[\p{L}\p{N}'-]+", RegexOptions.Compiled);

    public static (string Misheard, string Corrected)? DetectCorrection(string insertedText, string editedText)
    {
        if (string.IsNullOrWhiteSpace(insertedText) || string.IsNullOrWhiteSpace(editedText))
            return null;
        if (string.Equals(insertedText.Trim(), editedText.Trim(), StringComparison.Ordinal))
            return null;

        var origTokens = TokenRegex.Matches(insertedText).Select(m => m.Value).ToList();
        var newTokens = TokenRegex.Matches(editedText).Select(m => m.Value).ToList();

        // Only learn when the structure stayed aligned (same token count, 1 changed word)
        if (origTokens.Count == 0 || origTokens.Count != newTokens.Count)
            return null;

        var diffs = new List<(string Old, string New)>();
        for (var i = 0; i < origTokens.Count; i++)
        {
            if (!string.Equals(origTokens[i], newTokens[i], StringComparison.Ordinal))
                diffs.Add((origTokens[i], newTokens[i]));
        }

        if (diffs.Count != 1) return null;
        var (oldTok, newTok) = diffs[0];
        if (oldTok.Length < 2 || newTok.Length < 2) return null;
        return (oldTok, newTok);
    }

    public static string ApplyLearnedVocabulary(string text, IReadOnlyList<LearnedCorrection> vocabulary)
    {
        if (string.IsNullOrWhiteSpace(text) || vocabulary.Count == 0) return text;
        var updated = text;
        foreach (var item in vocabulary)
        {
            var pattern = $@"\b{Regex.Escape(item.Misheard)}\b";
            // A MatchEvaluator returns the learned word verbatim; as a replacement string, $-sequences would be substituted.
            updated = Regex.Replace(updated, pattern, _ => item.Corrected, RegexOptions.IgnoreCase);
        }
        return updated;
    }
}

/// <summary>
/// End-to-end self-learning dictation controller: STT transcription, learned vocabulary application,
/// Win32 text insertion, inserted-text memory monitoring, and SQLite archive.
/// </summary>
public sealed class DictationController : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly IAudioService _audio;
    private readonly IInputService _input;
    private readonly IUiaService _uia;
    private readonly ISecretStore _secrets;
    private readonly AutherDatabase _db;
    private readonly ILocalSttService? _localStt;
    private readonly DictationHotkeyStateMachine _stateMachine = new();

    /// <summary>Optional provider of user-defined vocabulary words (comma/line separated) merged into the STT prompt.</summary>
    public Func<string>? CustomVocabularyProvider { get; set; }

    private string? _lastInsertedText;
    private string? _lastPreInsertText;
    private DateTimeOffset _lastInsertedAt;

    public DictationHotkeyState State => _stateMachine.State;

    public DictationController(
        IAudioService audio,
        IInputService input,
        IUiaService uia,
        ISecretStore secrets,
        AutherDatabase db,
        ILocalSttService? localStt = null)
    {
        _audio = audio;
        _input = input;
        _uia = uia;
        _secrets = secrets;
        _db = db;
        _localStt = localStt;
    }

    public async Task<string?> HandleHotkeyAsync(bool isDown, AudioConfig config, CancellationToken ct = default)
    {
        var (start, stop) = _stateMachine.OnKeyChanged(isDown, DateTimeOffset.UtcNow);
        if (start)
        {
            _audio.PlayChime("dictation_start");
            _audio.StartRecording();
            return null;
        }

        if (!stop) return null;

        var wavBytes = _audio.StopRecordingWav();
        _audio.PlayChime("dictation_done");
        if (wavBytes.Length < 512) return null;

        var raw = await TranscribeWavAsync(wavBytes, config, ct);
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var vocab = _db.LoadCorrections();
        var cleaned = DictationCorrectionDetector.ApplyLearnedVocabulary(raw.Trim(), vocab);
        var fg = _uia.GetForegroundSignature();

        // Snapshot the field before insertion so post-dictation edits can be diffed
        // against just the inserted span instead of the whole document.
        var preInsertText = _uia.ReadFocusedTextValue();
        _input.TypeText(cleaned);
        _lastInsertedText = cleaned;
        _lastPreInsertText = preInsertText;
        _lastInsertedAt = DateTimeOffset.UtcNow;

        _db.SaveDictationEntry(new DictationArchiveEntry(
            Guid.NewGuid().ToString("N")[..10],
            raw,
            cleaned,
            fg.ProcessName,
            DateTimeOffset.UtcNow));

        // Watch briefly for manual user correction in the focused control
        _ = MonitorForCorrectionAsync(cleaned);
        return cleaned;
    }

    public async Task<string> TranscribeWavAsync(byte[] wavBytes, AudioConfig config, CancellationToken ct = default)
    {
        if (wavBytes.Length < 512) return string.Empty;

        var vocab = _db.LoadCorrections();
        var customWords = (CustomVocabularyProvider?.Invoke() ?? string.Empty)
            .Split(new[] { ',', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(w => w.Length is > 1 and < 60)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(40)
            .ToList();
        var promptParts = new List<string> { "Auther, Notepad, Chrome, VS Code, Work Shelf, Voice Studio, 3D engine." };
        promptParts.AddRange(vocab.Take(25).Select(v => v.Corrected));
        promptParts.AddRange(customWords);
        var promptHint = string.Join(", ", promptParts);

        // 1. Try cloud or local Whisper HTTP endpoint when user explicitly prefers cloud STT and has a key/localhost
        var apiKey = _secrets.ReadSecret("audio:stt");
        var isLocalHttp = config.SttBaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) ||
                          config.SttBaseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);

        if (!config.PreferLocalWhisperStt && (isLocalHttp || !string.IsNullOrWhiteSpace(apiKey)))
        {
            var cloud = await TryTranscribeHttpAsync(wavBytes, config, apiKey, promptHint, ct);
            if (!string.IsNullOrWhiteSpace(cloud)) return cloud;
        }

        // 2. Fast, high-accuracy local Whisper.cpp neural STT (default, zero API key, ~250-600ms!)
        if (_localStt is not null)
        {
            var localText = await _localStt.TranscribeWavAsync(wavBytes, config.Language, promptHint, ct);
            if (!string.IsNullOrWhiteSpace(localText)) return localText;
        }

        // 3. Fallback to HTTP STT if user has a key configured even when PreferLocalWhisperStt is true
        if (config.PreferLocalWhisperStt && (isLocalHttp || !string.IsNullOrWhiteSpace(apiKey)))
        {
            var cloud = await TryTranscribeHttpAsync(wavBytes, config, apiKey, promptHint, ct);
            if (!string.IsNullOrWhiteSpace(cloud)) return cloud;
        }

        return string.Empty;
    }

    private async Task<string> TryTranscribeHttpAsync(
        byte[] wavBytes,
        AudioConfig config,
        string? apiKey,
        string promptHint,
        CancellationToken ct)
    {
        try
        {
            // Alibaba Cloud Model Studio (DashScope) has no /audio/transcriptions — speech models
            // run through chat completions with an input_audio message instead.
            var isDashScope = config.SttBaseUrl.Contains("aliyuncs.com", StringComparison.OrdinalIgnoreCase) ||
                              config.SttBaseUrl.Contains("dashscope", StringComparison.OrdinalIgnoreCase) ||
                              config.SttBaseUrl.Contains("qwencloudapi.com", StringComparison.OrdinalIgnoreCase) ||
                              config.SttBaseUrl.Contains("maas.", StringComparison.OrdinalIgnoreCase);
            if (isDashScope && !config.SttBaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) &&
                !config.SttBaseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase))
            {
                return await TryTranscribeDashScopeAsync(wavBytes, config, apiKey, promptHint, ct);
            }

            var url = config.SttBaseUrl.TrimEnd('/') + "/audio/transcriptions";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var form = new MultipartFormDataContent();
            var fileContent = new ByteArrayContent(wavBytes);
            fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("audio/wav");
            form.Add(fileContent, "file", "dictation.wav");
            form.Add(new StringContent(config.SttModel), "model");
            if (!string.IsNullOrWhiteSpace(config.Language))
                form.Add(new StringContent(config.Language), "language");
            form.Add(new StringContent(promptHint), "prompt");

            req.Content = form;
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return string.Empty;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("text", out var t) ? (t.GetString() ?? string.Empty).Trim() : string.Empty;
        }
        catch when (!ct.IsCancellationRequested)
        {
            return string.Empty;
        }
    }

    /// <summary>DashScope ASR via chat completions: input_audio message + asr_options.</summary>
    private async Task<string> TryTranscribeDashScopeAsync(
        byte[] wavBytes,
        AudioConfig config,
        string? apiKey,
        string promptHint,
        CancellationToken ct)
    {
        try
        {
            var url = config.SttBaseUrl.TrimEnd('/') + "/chat/completions";
            var model = config.SttModel.Trim();
            if (model.Length == 0 || model is "whisper-1" or "whisper-large-v3" or "whisper-large-v3-turbo")
                model = "qwen3-asr-flash";

            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            var payload = JsonSerializer.Serialize(new
            {
                model,
                messages = new object[]
                {
                    new { role = "system", content = $"You are a speech transcription engine. Transcribe exactly what is said. Bias toward these terms: {promptHint}" },
                    new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new
                            {
                                type = "input_audio",
                                input_audio = new
                                {
                                    data = $"data:audio/wav;base64,{Convert.ToBase64String(wavBytes)}",
                                    format = "wav"
                                }
                            }
                        }
                    }
                },
                asr_options = new { enable_itn = false }
            });
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return string.Empty;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content))
            {
                return (content.GetString() ?? string.Empty).Trim();
            }
            return string.Empty;
        }
        catch when (!ct.IsCancellationRequested)
        {
            return string.Empty;
        }
    }

    private async Task MonitorForCorrectionAsync(string insertedText)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            if (_lastInsertedText != insertedText || DateTimeOffset.UtcNow - _lastInsertedAt > TimeSpan.FromSeconds(15))
                return;
            var current = _uia.ReadFocusedTextValue();
            if (string.IsNullOrWhiteSpace(current)) return;

            // Diff only the region the dictation occupied — comparing the whole field
            // against the dictated snippet can never produce equal token counts.
            var editedRegion = ExtractEditedRegion(_lastPreInsertText, current, insertedText);
            if (editedRegion is null) return;

            var learned = DictationCorrectionDetector.DetectCorrection(insertedText, editedRegion);
            if (learned is { } pair)
                _db.UpsertCorrection(pair.Misheard, pair.Corrected);
        }
        catch { }
    }

    /// <summary>
    /// Returns the span of <paramref name="after"/> that replaced the dictated text:
    /// the changed middle when a pre-insert snapshot exists, else a token-anchored window.
    /// </summary>
    public static string? ExtractEditedRegion(string? before, string after, string insertedText)
    {
        if (!string.IsNullOrEmpty(before))
        {
            var prefix = CommonPrefixLength(before, after);
            var suffix = CommonSuffixLength(before, after, prefix);
            if (after.Length - prefix - suffix > 0)
                return after.Substring(prefix, after.Length - prefix - suffix);
        }
        return ExtractSpanByTokens(after, insertedText);
    }

    private static int CommonPrefixLength(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        var i = 0;
        while (i < n && a[i] == b[i]) i++;
        return i;
    }

    private static int CommonSuffixLength(string a, string b, int prefixLen)
    {
        var i = 0;
        while (i < a.Length - prefixLen && i < b.Length - prefixLen &&
               a[a.Length - 1 - i] == b[b.Length - 1 - i]) i++;
        return i;
    }

    private static string? ExtractSpanByTokens(string after, string insertedText)
    {
        var words = insertedText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        var first = words[0];
        var last = words[^1];
        var maxSpan = insertedText.Length * 2 + 64;

        string? best = null;
        var bestLen = int.MaxValue;
        var searchFrom = 0;
        while (searchFrom < after.Length)
        {
            var start = after.IndexOf(first, searchFrom, StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;
            var endSearchFrom = start + first.Length;
            var lastIdx = after.IndexOf(last, endSearchFrom, StringComparison.OrdinalIgnoreCase);
            if (lastIdx >= 0 && lastIdx - start <= maxSpan)
            {
                var spanLen = lastIdx + last.Length - start;
                if (spanLen < bestLen)
                {
                    bestLen = spanLen;
                    best = after.Substring(start, spanLen);
                }
            }
            searchFrom = start + 1;
        }
        return best;
    }

    public void Dispose() => _http.Dispose();
}
