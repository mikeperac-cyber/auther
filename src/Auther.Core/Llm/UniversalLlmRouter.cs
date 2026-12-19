using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Auther.Contracts;

namespace Auther.Core.Llm;

public sealed record ChatMessage(string Role, string Content, string? ImageBase64Jpeg = null);

public sealed record LlmStreamChunk(
    string? DeltaText = null,
    ToolCallRequest? CompletedToolCall = null,
    bool Done = false,
    string? Error = null);

public sealed record ModelCapabilities(
    bool SupportsVision,
    bool SupportsTools,
    bool SupportsThinking);

/// <summary>
/// Universal BYOK + local LLM router with:
/// - Native Ollama /api/chat NDJSON streaming (think=false, keep_alive=6m, num_ctx=4096)
/// - Live Ollama /api/show capability detection (vision / tools / thinking)
/// - OpenAI-compatible SSE streaming with automatic HTTP 400 retry without tools/vision
/// - Streaming &lt;think&gt;...&lt;/think&gt; filter so reasoning tokens are never spoken aloud
/// - Resilient &lt;tool_call&gt; fallback for non-tool models &amp; context compaction
/// </summary>
public sealed class UniversalLlmRouter : IDisposable
{
    private static readonly Regex FallbackToolRegex = new(
        @"<tool_call>([\s\S]*?)</tool_call>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly HttpClient _http;
    private readonly ISecretStore _secrets;
    private readonly ConcurrentDictionary<string, ModelCapabilities> _capabilityCache = new(StringComparer.OrdinalIgnoreCase);

    public UniversalLlmRouter(ISecretStore secrets, HttpClient? httpClient = null)
    {
        _secrets = secrets;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
    }

    public static bool IsOllamaProfile(ProviderProfile profile) =>
        profile.Kind == ProviderKind.Ollama ||
        profile.BaseUrl.Contains(":11434", StringComparison.OrdinalIgnoreCase);

    public static string GetOllamaOrigin(string baseUrl)
    {
        var trimmed = (baseUrl ?? "http://localhost:11434").TrimEnd('/');
        if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^3];
        return trimmed.TrimEnd('/');
    }

    public async Task<IReadOnlyList<DiscoveredServer>> ProbeLocalServersAsync(CancellationToken ct = default)
    {
        var candidates = new (string Name, ProviderKind Kind, string BaseUrl)[]
        {
            ("Ollama", ProviderKind.Ollama, "http://localhost:11434/v1"),
            ("LM Studio", ProviderKind.LmStudio, "http://localhost:1234/v1"),
            ("llama.cpp", ProviderKind.LlamaCpp, "http://localhost:8080/v1"),
            ("Local OpenAI Proxy", ProviderKind.OpenAiCompatible, "http://localhost:3000/v1")
        };

        var tasks = candidates.Select(async c =>
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromMilliseconds(1500));
                if (c.Kind == ProviderKind.Ollama)
                {
                    using var resp = await _http.GetAsync($"{GetOllamaOrigin(c.BaseUrl)}/api/tags", cts.Token);
                    if (!resp.IsSuccessStatusCode) return null;
                    var json = await resp.Content.ReadAsStringAsync(cts.Token);
                    var models = ParseOllamaTagsList(json);
                    return new DiscoveredServer(c.Name, c.Kind, c.BaseUrl, models);
                }
                else
                {
                    using var resp = await _http.GetAsync($"{c.BaseUrl}/models", cts.Token);
                    if (!resp.IsSuccessStatusCode) return null;
                    var json = await resp.Content.ReadAsStringAsync(cts.Token);
                    var models = ParseModelList(json);
                    return new DiscoveredServer(c.Name, c.Kind, c.BaseUrl, models);
                }
            }
            catch { return null; }
        });

        var results = await Task.WhenAll(tasks);
        return results.Where(r => r is not null).Cast<DiscoveredServer>().ToList();
    }

    public async Task<IReadOnlyList<string>> FetchModelsAsync(ProviderProfile profile, CancellationToken ct = default)
    {
        if (IsOllamaProfile(profile))
        {
            var url = $"{GetOllamaOrigin(profile.BaseUrl)}/api/tags";
            using var resp = await _http.GetAsync(url, ct);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(ct);
            return ParseOllamaTagsList(json);
        }

        var openAiUrl = profile.BaseUrl.TrimEnd('/') + "/models";
        using var req = new HttpRequestMessage(HttpMethod.Get, openAiUrl);
        ApplyAuthHeaders(req, profile);
        using var r2 = await _http.SendAsync(req, ct);
        r2.EnsureSuccessStatusCode();
        var body = await r2.Content.ReadAsStringAsync(ct);
        return ParseModelList(body);
    }

    /// <summary>Queries Ollama's /api/show endpoint once and caches exact vision/tools/thinking support per model.</summary>
    public async Task<ModelCapabilities> GetCapabilitiesAsync(ProviderProfile profile, CancellationToken ct = default)
    {
        var key = $"{profile.BaseUrl.TrimEnd('/')}|{profile.ModelId}";
        if (_capabilityCache.TryGetValue(key, out var cached))
            return cached;

        if (await TryGetOllamaCapabilitiesAsync(profile, ct) is { } probed)
        {
            _capabilityCache[key] = probed;
            return probed;
        }

        return new ModelCapabilities(profile.SupportsVision, profile.SupportsNativeTools, false);
    }

    /// <summary>
    /// Explicit Ollama capability probe. Returns null when the server did not answer or report capabilities,
    /// so callers (e.g. auto-discovery) never mistake the optimistic profile defaults for a confirmed result.
    /// </summary>
    public async Task<ModelCapabilities?> TryGetOllamaCapabilitiesAsync(ProviderProfile profile, CancellationToken ct = default)
    {
        if (!IsOllamaProfile(profile)) return null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            var showUrl = $"{GetOllamaOrigin(profile.BaseUrl)}/api/show";
            var payload = JsonSerializer.Serialize(new { name = profile.ModelId });
            using var resp = await _http.PostAsync(showUrl, new StringContent(payload, Encoding.UTF8, "application/json"), cts.Token);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(cts.Token);
            return ParseOllamaShowCapabilities(json);
        }
        catch { return null; }
    }

    /// <summary>
    /// Enforces a single resident Ollama model: unloads every model reported by /api/ps
    /// that isn't the active one (keep_alive=0), so only one model occupies VRAM at a time.
    /// Returns the number of models unloaded.
    /// </summary>
    public async Task<int> UnloadOtherOllamaModelsAsync(string ollamaBaseUrl, string keepModelId, CancellationToken ct = default)
    {
        var unloaded = 0;
        try
        {
            var origin = GetOllamaOrigin(ollamaBaseUrl);
            using var resp = await _http.GetAsync($"{origin}/api/ps", ct);
            if (!resp.IsSuccessStatusCode) return 0;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("models", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return 0;

            var keep = (keepModelId ?? string.Empty).Trim();
            foreach (var m in arr.EnumerateArray())
            {
                var name = m.TryGetProperty("name", out var n) ? n.GetString()
                    : m.TryGetProperty("model", out var mm) ? mm.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var isKeep = keep.Length > 0 &&
                    (name.Equals(keep, StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith(keep + ":", StringComparison.OrdinalIgnoreCase) ||
                     (name.StartsWith(keep, StringComparison.OrdinalIgnoreCase) &&
                      name.Length > keep.Length && name[keep.Length] is ':' or '-'));
                if (isKeep) continue;

                try
                {
                    var body = JsonSerializer.Serialize(new { model = name, keep_alive = 0 });
                    using var unloadReq = new HttpRequestMessage(HttpMethod.Post, $"{origin}/api/generate")
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/json")
                    };
                    using var unloadResp = await _http.SendAsync(unloadReq, ct);
                    if (unloadResp.IsSuccessStatusCode) unloaded++;
                }
                catch { }
            }
        }
        catch { }
        return unloaded;
    }

    /// <summary>
    /// Pre-loads a model into VRAM with a minimal /api/generate call (num_predict=1, keep_alive=6m)
    /// so the first real request doesn't pay model-load latency. Fire-and-forget safe.
    /// </summary>
    public async Task<bool> WarmupOllamaModelAsync(string ollamaBaseUrl, string modelId, CancellationToken ct = default)
    {
        try
        {
            var origin = GetOllamaOrigin(ollamaBaseUrl);
            var body = JsonSerializer.Serialize(new
            {
                model = modelId,
                prompt = "hi",
                stream = false,
                keep_alive = "6m",
                options = new { num_predict = 1, num_ctx = 4096 }
            });
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{origin}/api/generate")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            using var resp = await _http.SendAsync(req, ct);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public static ModelCapabilities ParseOllamaShowCapabilities(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("capabilities", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var set = arr.EnumerateArray()
                    .Select(e => e.GetString() ?? string.Empty)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                return new ModelCapabilities(
                    SupportsVision: set.Contains("vision"),
                    SupportsTools: set.Contains("tools"),
                    SupportsThinking: set.Contains("thinking"));
            }
        }
        catch { }
        return new ModelCapabilities(SupportsVision: false, SupportsTools: false, SupportsThinking: false);
    }

    /// <summary>Picks the fastest well-rounded Ollama model from installed tags (prefers fast vision+tools models).</summary>
    public static string PickBestOllamaModel(IReadOnlyList<string> models)
    {
        if (models.Count == 0) return "qwen3.5:4b";
        // Models before qwen2.5vl:7b all expose the "tools" capability in Ollama. qwen2.5vl is vision-only
        // in current Ollama builds so it belongs at the end: a model that cannot call tools cannot act.
        string[] preferred = ["qwen3.5:4b", "gemma4:e2b", "qwen3.5:9b", "gemma4:e4b", "lfm2.5:8b", "deepseek-r1:8b", "qwen2.5vl:7b"];
        foreach (var pref in preferred)
        {
            var hit = models.FirstOrDefault(m => m.Equals(pref, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }
        return models[0];
    }

    /// <summary>True when the profile expects tools but the model cannot call them natively and the prompt must teach the text protocol.</summary>
    public static bool ShouldInjectPromptTools(ProviderProfile profile, ModelCapabilities caps, string? toolsJsonArray) =>
        profile.SupportsNativeTools
        && !profile.CompactPromptMode
        && !caps.SupportsTools
        && !string.IsNullOrWhiteSpace(toolsJsonArray)
        && toolsJsonArray.Trim() != "[]";

    /// <summary>
    /// Returns a copy of the conversation whose system message teaches the &lt;tool_call&gt; JSON protocol for models
    /// without native function calling. The original history is not mutated.
    /// </summary>
    public static IReadOnlyList<ChatMessage> WithPromptToolInstructions(IReadOnlyList<ChatMessage> messages, string toolsJsonArray)
    {
        var protocol = """

            TOOL PROTOCOL — the selected model does not expose native function calling, but Auther can still act.
            When the user asks you to do something on the desktop, call the matching tool by emitting one or more blocks exactly like this:
            <tool_call>{"name":"tool_name","arguments":{"arg":"value"}}</tool_call>
            Rules: use only the tool names and argument names from the schema below; arguments must be a valid JSON object; emit one <tool_call> block per call; do not wrap the block in Markdown code fences; after the blocks, wait for the tool result instead of claiming the action already happened.
            Available tools (JSON schema):
            """ + toolsJsonArray;

        var list = messages.ToList();
        var sysIndex = list.FindIndex(m => m.Role == "system");
        if (sysIndex >= 0)
            list[sysIndex] = list[sysIndex] with { Content = list[sysIndex].Content + protocol };
        else
            list.Insert(0, new ChatMessage("system", protocol.TrimStart()));
        return list;
    }

    public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
        ProviderProfile profile,
        IReadOnlyList<ChatMessage> messages,
        string? toolsJsonArray = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var compacted = CompactMessages(messages);
        var caps = await GetCapabilitiesAsync(profile, ct);
        // Ollama can report a model without native tool support (e.g. qwen2.5vl:7b is completion+vision
        // only). Rather than silently dropping the tools and leaving the model unable to act, teach the
        // already-supported <tool_call> text protocol and let the fallback parser turn it into calls.
        if (ShouldInjectPromptTools(profile, caps, toolsJsonArray))
        {
            compacted = WithPromptToolInstructions(compacted, toolsJsonArray!);
            toolsJsonArray = null;
        }

        if (IsOllamaProfile(profile))
        {
            await foreach (var chunk in StreamOllamaNativeAsync(profile, compacted, toolsJsonArray, caps, ct))
                yield return chunk;
            yield break;
        }

        await foreach (var chunk in StreamOpenAiCompatibleAsync(profile, compacted, toolsJsonArray, caps, ct))
            yield return chunk;
    }

    /// <summary>
    /// Native Ollama /api/chat NDJSON streaming:
    /// - Sets think=false on reasoning models (qwen3.5, gemma4, deepseek-r1, lfm2.5) for 5x faster responses
    /// - Sets keep_alive="6m" and num_ctx=4096 so Ollama auto-ejects the model from VRAM after ~6 min idle
    /// - Respects exact /api/show vision &amp; tools capabilities and auto-retries on HTTP 400 mismatch
    /// </summary>
    private async IAsyncEnumerable<LlmStreamChunk> StreamOllamaNativeAsync(
        ProviderProfile profile,
        IReadOnlyList<ChatMessage> messages,
        string? toolsJsonArray,
        ModelCapabilities caps,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var url = $"{GetOllamaOrigin(profile.BaseUrl)}/api/chat";
        var useVision = profile.SupportsVision && caps.SupportsVision;
        var useTools = profile.SupportsNativeTools && !profile.CompactPromptMode && caps.SupportsTools && !string.IsNullOrWhiteSpace(toolsJsonArray);
        var disableThink = caps.SupportsThinking;
        var effectiveMessages = messages;
        var promptToolsInjected = false;

        HttpResponseMessage? resp = null;
        string? lastErr = null;

        // Up to 3 attempts so capability mismatches (tools / images / think) self-heal cleanly
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var body = BuildOllamaNativePayload(profile, effectiveMessages, useTools ? toolsJsonArray : null, useVision, disableThink);
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            ApplyAuthHeaders(req, profile);

            try
            {
                resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (Exception ex)
            {
                lastErr = ex.Message;
                resp = null;
                break;
            }

            if (resp.IsSuccessStatusCode) break;

            var errBody = await resp.Content.ReadAsStringAsync(ct);
            var status = (int)resp.StatusCode;
            resp.Dispose();
            resp = null;
            lastErr = $"HTTP {status}: {errBody}";

            if (status is 400 or 422)
            {
                var changed = false;
                if (useTools && errBody.Contains("tool", StringComparison.OrdinalIgnoreCase))
                {
                    useTools = false;
                    // Advertised tools were rejected: keep the turn able to act by teaching the text protocol.
                    if (!promptToolsInjected && !string.IsNullOrWhiteSpace(toolsJsonArray))
                    {
                        effectiveMessages = WithPromptToolInstructions(effectiveMessages, toolsJsonArray);
                        promptToolsInjected = true;
                    }
                    changed = true;
                }
                if (useVision && (errBody.Contains("image", StringComparison.OrdinalIgnoreCase) || errBody.Contains("vision", StringComparison.OrdinalIgnoreCase)))
                {
                    useVision = false;
                    changed = true;
                }
                if (disableThink && errBody.Contains("think", StringComparison.OrdinalIgnoreCase))
                {
                    disableThink = false;
                    changed = true;
                }
                if (changed)
                {
                    _capabilityCache[$"{profile.BaseUrl.TrimEnd('/')}|{profile.ModelId}"] =
                        new ModelCapabilities(useVision, useTools, disableThink);
                    continue;
                }
            }
            break;
        }

        if (resp is null)
        {
            yield return new LlmStreamChunk(Done: true, Error: lastErr ?? "Ollama request failed.");
            yield break;
        }

        using (resp)
        {
            using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);

            var thinkFilter = new StreamingThinkTagFilter();
            var toolCallFilter = new StreamingToolCallTagFilter();
            var textAccumulator = new StringBuilder();
            var completedCalls = new List<ToolCallRequest>();

            string? streamError = null;
            while (!ct.IsCancellationRequested)
            {
                string? line;
                try { line = await reader.ReadLineAsync(ct); }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    // A dropped connection must surface as an error chunk, not an exception that ends the turn.
                    streamError = $"Stream interrupted: {ex.Message}";
                    break;
                }
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                if (TryParseOllamaNdjsonLine(line, out var rawDelta, out var lineToolCalls, out var done))
                {
                    if (!string.IsNullOrEmpty(rawDelta))
                    {
                        var visible = thinkFilter.Push(rawDelta);
                        if (!string.IsNullOrEmpty(visible))
                        {
                            // Keep raw markup in the accumulator for fallback tool-call parsing,
                            // but never leak <tool_call> JSON into the UI bubble or TTS.
                            textAccumulator.Append(visible);
                            var display = toolCallFilter.Push(visible);
                            if (!string.IsNullOrEmpty(display))
                                yield return new LlmStreamChunk(DeltaText: display);
                        }
                    }
                    if (lineToolCalls.Count > 0)
                        completedCalls.AddRange(lineToolCalls);
                    if (done) break;
                }
                else if (TryReadStreamError(line, out var err))
                {
                    streamError = err;
                    break;
                }
            }

            if (streamError is not null)
            {
                yield return new LlmStreamChunk(Done: true, Error: streamError);
                yield break;
            }

            var flushed = thinkFilter.Flush();
            if (!string.IsNullOrEmpty(flushed))
            {
                textAccumulator.Append(flushed);
                var displayFlushed = toolCallFilter.Push(flushed);
                if (!string.IsNullOrEmpty(displayFlushed))
                    yield return new LlmStreamChunk(DeltaText: displayFlushed);
            }
            var toolCallTail = toolCallFilter.Flush();
            if (!string.IsNullOrEmpty(toolCallTail))
                yield return new LlmStreamChunk(DeltaText: toolCallTail);

            foreach (var call in completedCalls)
                yield return new LlmStreamChunk(CompletedToolCall: call);

            if (completedCalls.Count == 0 && textAccumulator.Length > 0)
            {
                foreach (var parsed in ExtractFallbackToolCalls(textAccumulator.ToString()))
                    yield return new LlmStreamChunk(CompletedToolCall: parsed);
            }

            yield return new LlmStreamChunk(Done: true);
        }
    }

    private async IAsyncEnumerable<LlmStreamChunk> StreamOpenAiCompatibleAsync(
        ProviderProfile profile,
        IReadOnlyList<ChatMessage> messages,
        string? toolsJsonArray,
        ModelCapabilities caps,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var url = profile.BaseUrl.TrimEnd('/') + "/chat/completions";
        var useVision = profile.SupportsVision && caps.SupportsVision;
        var useTools = profile.SupportsNativeTools && !profile.CompactPromptMode && caps.SupportsTools && !string.IsNullOrWhiteSpace(toolsJsonArray);
        var effectiveMessages = messages;
        var promptToolsInjected = false;

        HttpResponseMessage? resp = null;
        string? sendError = null;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var effectiveProfile = profile with { SupportsVision = useVision, SupportsNativeTools = useTools };
            var body = BuildRequestPayload(effectiveProfile, effectiveMessages, useTools ? toolsJsonArray : null);
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            ApplyAuthHeaders(req, profile);

            try
            {
                resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (Exception ex)
            {
                sendError = ex.Message;
                resp = null;
                break;
            }

            if (resp.IsSuccessStatusCode) break;

            var err = await resp.Content.ReadAsStringAsync(ct);
            var status = (int)resp.StatusCode;
            resp.Dispose();
            resp = null;
            sendError = $"HTTP {status}: {err}";

            if (status is 400 or 422)
            {
                var changed = false;
                if (useTools && err.Contains("tool", StringComparison.OrdinalIgnoreCase))
                {
                    useTools = false;
                    // Advertised tools were rejected: keep the turn able to act by teaching the text protocol.
                    if (!promptToolsInjected && !string.IsNullOrWhiteSpace(toolsJsonArray))
                    {
                        effectiveMessages = WithPromptToolInstructions(effectiveMessages, toolsJsonArray);
                        promptToolsInjected = true;
                    }
                    changed = true;
                }
                if (useVision && (err.Contains("image", StringComparison.OrdinalIgnoreCase) || err.Contains("vision", StringComparison.OrdinalIgnoreCase) || err.Contains("multimodal", StringComparison.OrdinalIgnoreCase)))
                {
                    useVision = false;
                    changed = true;
                }
                if (changed)
                {
                    _capabilityCache[$"{profile.BaseUrl.TrimEnd('/')}|{profile.ModelId}"] =
                        new ModelCapabilities(useVision, useTools, caps.SupportsThinking);
                    continue;
                }
            }
            break;
        }

        if (resp is null)
        {
            yield return new LlmStreamChunk(Done: true, Error: sendError ?? "Request failed.");
            yield break;
        }

        using (resp)
        {
            using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);

            var thinkFilter = new StreamingThinkTagFilter();
            var toolCallFilter = new StreamingToolCallTagFilter();
            var nativeToolAccumulators = new Dictionary<int, (string Id, string Name, StringBuilder Args)>();
            var textAccumulator = new StringBuilder();

            string? streamError = null;
            while (!ct.IsCancellationRequested)
            {
                string? line;
                try { line = await reader.ReadLineAsync(ct); }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    // A dropped connection must surface as an error chunk, not an exception that ends the turn.
                    streamError = $"Stream interrupted: {ex.Message}";
                    break;
                }
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    // Some gateways emit an error object or an "event: error" line without the data: prefix.
                    if (TryReadStreamError(line, out var bareErr))
                    {
                        streamError = bareErr;
                        break;
                    }
                    continue;
                }
                var data = line["data:".Length..].Trim();
                if (data == "[DONE]") break;

                if (TryParseSseDelta(data, out var deltaText, out var toolDeltas))
                {
                    if (!string.IsNullOrEmpty(deltaText))
                    {
                        var visible = thinkFilter.Push(deltaText);
                        if (!string.IsNullOrEmpty(visible))
                        {
                            textAccumulator.Append(visible);
                            var display = toolCallFilter.Push(visible);
                            if (!string.IsNullOrEmpty(display))
                                yield return new LlmStreamChunk(DeltaText: display);
                        }
                    }

                    foreach (var td in toolDeltas)
                    {
                        if (!nativeToolAccumulators.TryGetValue(td.Index, out var acc))
                            acc = (td.Id ?? Guid.NewGuid().ToString("N")[..8], string.Empty, new StringBuilder()); // name is appended below
                        if (!string.IsNullOrEmpty(td.Id)) acc.Id = td.Id;
                        if (!string.IsNullOrEmpty(td.Name)) acc.Name += td.Name;
                        if (!string.IsNullOrEmpty(td.ArgsChunk)) acc.Args.Append(td.ArgsChunk);
                        nativeToolAccumulators[td.Index] = acc;
                    }
                }
                else if (TryReadStreamError(data, out var err))
                {
                    streamError = err;
                    break;
                }
            }

            if (streamError is not null)
            {
                yield return new LlmStreamChunk(Done: true, Error: streamError);
                yield break;
            }

            var flushed = thinkFilter.Flush();
            if (!string.IsNullOrEmpty(flushed))
            {
                textAccumulator.Append(flushed);
                var displayFlushed = toolCallFilter.Push(flushed);
                if (!string.IsNullOrEmpty(displayFlushed))
                    yield return new LlmStreamChunk(DeltaText: displayFlushed);
            }
            var toolCallTail = toolCallFilter.Flush();
            if (!string.IsNullOrEmpty(toolCallTail))
                yield return new LlmStreamChunk(DeltaText: toolCallTail);

            foreach (var (_, acc) in nativeToolAccumulators.OrderBy(kv => kv.Key))
            {
                if (!string.IsNullOrWhiteSpace(acc.Name))
                    yield return new LlmStreamChunk(CompletedToolCall: new ToolCallRequest(acc.Id, acc.Name.Trim(), NormalizeArgs(acc.Args.ToString())));
            }

            if (nativeToolAccumulators.Count == 0 && textAccumulator.Length > 0)
            {
                foreach (var parsed in ExtractFallbackToolCalls(textAccumulator.ToString()))
                    yield return new LlmStreamChunk(CompletedToolCall: parsed);
            }

            yield return new LlmStreamChunk(Done: true);
        }
    }

    public static string BuildOllamaNativePayload(
        ProviderProfile profile,
        IReadOnlyList<ChatMessage> messages,
        string? toolsJsonArray,
        bool includeVision,
        bool disableThinking)
    {
        var serializedMsgs = messages.Select<ChatMessage, object>(m =>
        {
            if (includeVision && !string.IsNullOrEmpty(m.ImageBase64Jpeg))
            {
                return new
                {
                    role = m.Role,
                    content = m.Content,
                    images = new[] { m.ImageBase64Jpeg }
                };
            }
            return new { role = m.Role, content = m.Content };
        }).ToList();

        var dict = new Dictionary<string, object?>
        {
            ["model"] = profile.ModelId,
            ["stream"] = true,
            ["keep_alive"] = "6m",
            ["messages"] = serializedMsgs,
            ["options"] = new Dictionary<string, object>
            {
                ["num_ctx"] = 4096,
                ["temperature"] = 0.35
            }
        };

        if (disableThinking)
            dict["think"] = false;

        if (!string.IsNullOrWhiteSpace(toolsJsonArray))
            dict["tools"] = JsonSerializer.Deserialize<JsonElement>(toolsJsonArray);

        return JsonSerializer.Serialize(dict);
    }

    public static bool TryParseOllamaNdjsonLine(
        string jsonLine,
        out string? deltaText,
        out List<ToolCallRequest> toolCalls,
        out bool done)
    {
        deltaText = null;
        toolCalls = [];
        done = false;
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.TryGetProperty("done", out var doneEl) && doneEl.ValueKind == JsonValueKind.True)
                done = true;

            if (root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object)
            {
                if (msg.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String)
                    deltaText = contentEl.GetString();

                if (msg.TryGetProperty("tool_calls", out var tcArr) && tcArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var tc in tcArr.EnumerateArray())
                    {
                        if (!tc.TryGetProperty("function", out var fn) || fn.ValueKind != JsonValueKind.Object) continue;
                        var name = fn.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        var argsJson = "{}";
                        if (fn.TryGetProperty("arguments", out var aEl))
                            argsJson = aEl.ValueKind == JsonValueKind.String ? NormalizeArgs(aEl.GetString()) : aEl.GetRawText();
                        toolCalls.Add(new ToolCallRequest(Guid.NewGuid().ToString("N")[..8], name.Trim(), argsJson));
                    }
                }
            }
            return deltaText is not null || toolCalls.Count > 0 || done;
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<ChatMessage> CompactMessages(
        IReadOnlyList<ChatMessage> messages,
        int maxTurnsToKeep = 16,
        int maxCharsBudget = 28000)
    {
        if (messages.Count <= maxTurnsToKeep && messages.Sum(m => m.Content.Length) <= maxCharsBudget)
            return messages;

        var result = new List<ChatMessage>();
        var system = messages.Where(m => m.Role == "system").ToList();
        var nonSystem = messages.Where(m => m.Role != "system").ToList();
        result.AddRange(system);

        if (nonSystem.Count > maxTurnsToKeep)
        {
            var dropped = nonSystem.Count - maxTurnsToKeep;
            var summaryLines = nonSystem.Take(dropped)
                .Select(m => $"{m.Role}: {(m.Content.Length > 120 ? m.Content[..120] + "…" : m.Content)}");
            result.Add(new ChatMessage("system", $"[Compacted earlier turns ({dropped})]\n" + string.Join("\n", summaryLines)));
            nonSystem = nonSystem.Skip(dropped).ToList();
        }

        // Enforce the character budget on its own: drop the oldest non-system turns until it fits
        // (the latest user message is always kept).
        while (nonSystem.Count > 1 && nonSystem.Sum(m => m.Content.Length) > maxCharsBudget)
            nonSystem.RemoveAt(0);

        // Keep image payload only on the most recent user message to minimize bandwidth
        var lastImgIdx = nonSystem.FindLastIndex(m => !string.IsNullOrEmpty(m.ImageBase64Jpeg));
        for (var i = 0; i < nonSystem.Count; i++)
        {
            var m = nonSystem[i];
            result.Add(i == lastImgIdx ? m : m with { ImageBase64Jpeg = null });
        }

        return result;
    }

    public static IReadOnlyList<ToolCallRequest> ExtractFallbackToolCalls(string text)
    {
        var list = new List<ToolCallRequest>();
        if (string.IsNullOrWhiteSpace(text)) return list;

        foreach (Match match in FallbackToolRegex.Matches(text))
        {
            var rawJson = match.Groups[1].Value;
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                var root = doc.RootElement;
                if (!root.TryGetProperty("name", out var nameEl)) continue;
                var name = nameEl.GetString();
                if (string.IsNullOrWhiteSpace(name)) continue;

                var argsJson = "{}";
                if (root.TryGetProperty("arguments", out var argsEl))
                {
                    argsJson = argsEl.ValueKind == JsonValueKind.String
                        ? NormalizeArgs(argsEl.GetString())
                        : argsEl.GetRawText();
                }

                list.Add(new ToolCallRequest(Guid.NewGuid().ToString("N")[..8], name.Trim(), argsJson));
            }
            catch { }
        }
        return list;
    }

    public static bool TryParseSseDelta(
        string jsonData,
        out string? deltaText,
        out List<(int Index, string? Id, string? Name, string? ArgsChunk)> toolDeltas)
    {
        deltaText = null;
        toolDeltas = [];
        try
        {
            using var doc = JsonDocument.Parse(jsonData);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                return false;
            var choice = choices[0];
            if (!choice.TryGetProperty("delta", out var delta))
                return false;

            if (delta.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String)
                deltaText = contentEl.GetString();

            if (delta.TryGetProperty("tool_calls", out var tcArr) && tcArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var tc in tcArr.EnumerateArray())
                {
                    // Continuation chunks may carry JSON null for id/name; a non-string value must not
                    // discard the arguments fragment in the same delta.
                    var idx = tc.TryGetProperty("index", out var iEl) && iEl.ValueKind == JsonValueKind.Number ? iEl.GetInt32() : 0;
                    var id = tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
                    string? name = null;
                    string? args = null;
                    if (tc.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                    {
                        if (fn.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String) name = nEl.GetString();
                        if (fn.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.String) args = aEl.GetString();
                    }
                    toolDeltas.Add((idx, id, name, args));
                }
            }
            return deltaText is not null || toolDeltas.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Empty or whitespace argument buffers (no-argument calls, dropped streams) become an empty JSON object so tool handlers never parse an empty string.</summary>
    internal static string NormalizeArgs(string? args) => string.IsNullOrWhiteSpace(args) ? "{}" : args;

    /// <summary>Reads an in-band error object (an "error" property holding a string or an object with "message") that a gateway emits mid-stream.</summary>
    internal static bool TryReadStreamError(string json, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("error", out var err)) return false;
            error = err.ValueKind switch
            {
                JsonValueKind.String => err.GetString() ?? string.Empty,
                JsonValueKind.Object when err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String => m.GetString() ?? string.Empty,
                _ => err.GetRawText()
            };
            return !string.IsNullOrWhiteSpace(error);
        }
        catch (JsonException) { return false; }
    }

    private void ApplyAuthHeaders(HttpRequestMessage req, ProviderProfile profile)
    {
        var apiKey = _secrets.ReadSecret(profile.SecretKeyId);
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        foreach (var (k, v) in profile.CustomHeaders)
        {
            // Header secrets never live in the profile JSON: a "secret:<keyId>" value is resolved from the credential store per request.
            var value = v;
            if (v.StartsWith("secret:", StringComparison.Ordinal))
            {
                value = _secrets.ReadSecret(v["secret:".Length..]) ?? string.Empty;
                if (string.IsNullOrEmpty(value)) continue;
            }
            req.Headers.TryAddWithoutValidation(k, value);
        }
    }

    private static string BuildRequestPayload(
        ProviderProfile profile,
        IReadOnlyList<ChatMessage> messages,
        string? toolsJsonArray)
    {
        var serializedMsgs = messages.Select<ChatMessage, object>(m =>
        {
            if (profile.SupportsVision && !string.IsNullOrEmpty(m.ImageBase64Jpeg))
            {
                return new
                {
                    role = m.Role,
                    content = new object[]
                    {
                        new { type = "text", text = m.Content },
                        new { type = "image_url", image_url = new { url = $"data:image/jpeg;base64,{m.ImageBase64Jpeg}" } }
                    }
                };
            }
            return new { role = m.Role, content = m.Content };
        }).ToList();

        var dict = new Dictionary<string, object?>
        {
            ["model"] = profile.ModelId,
            ["stream"] = true,
            ["messages"] = serializedMsgs
        };

        if (profile.SupportsNativeTools && !profile.CompactPromptMode && !string.IsNullOrWhiteSpace(toolsJsonArray))
            dict["tools"] = JsonSerializer.Deserialize<JsonElement>(toolsJsonArray);

        return JsonSerializer.Serialize(dict);
    }

    private static IReadOnlyList<string> ParseOllamaTagsList(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("models", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return [];
            return arr.EnumerateArray()
                .Select(el => el.TryGetProperty("name", out var n) ? n.GetString() : null)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return []; }
    }

    private static IReadOnlyList<string> ParseModelList(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return [];
            return data.EnumerateArray()
                .Select(el => el.TryGetProperty("id", out var id) ? id.GetString() : null)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return []; }
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// Incremental streaming filter that removes &lt;think&gt;...&lt;/think&gt; blocks cleanly across chunk boundaries
/// so reasoning models never leak internal thoughts into UI bubbles or spoken TTS audio.
/// </summary>
public sealed class StreamingThinkTagFilter
{
    private readonly StringBuilder _pending = new();
    private bool _insideThink;

    public string Push(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return string.Empty;
        _pending.Append(delta);
        var output = new StringBuilder();

        while (_pending.Length > 0)
        {
            var s = _pending.ToString();
            if (_insideThink)
            {
                var closeIdx = s.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
                if (closeIdx >= 0)
                {
                    _pending.Remove(0, closeIdx + "</think>".Length);
                    _insideThink = false;
                    continue;
                }
                // Keep only tail up to 8 chars in case "</think>" spans chunks
                if (_pending.Length > 8)
                    _pending.Remove(0, _pending.Length - 8);
                break;
            }
            else
            {
                var openIdx = s.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
                if (openIdx >= 0)
                {
                    if (openIdx > 0) output.Append(s[..openIdx]);
                    _pending.Remove(0, openIdx + "<think>".Length);
                    _insideThink = true;
                    continue;
                }
                // Hold trailing partial "<thin" across chunk boundaries
                var lastLt = s.LastIndexOf('<');
                if (lastLt >= 0 && s.Length - lastLt < "<think>".Length)
                {
                    if (lastLt > 0)
                    {
                        output.Append(s[..lastLt]);
                        _pending.Remove(0, lastLt);
                    }
                    break;
                }
                output.Append(s);
                _pending.Clear();
            }
        }

        return output.ToString();
    }

    public string Flush()
    {
        if (_insideThink || _pending.Length == 0)
        {
            _pending.Clear();
            return string.Empty;
        }
        var rest = _pending.ToString();
        _pending.Clear();
        return rest;
    }
}

/// <summary>
/// Incremental streaming filter that withholds &lt;tool_call&gt;...&lt;/tool_call&gt; blocks from the
/// visible stream so fallback tool-call JSON never reaches the UI bubble or spoken TTS audio,
/// even when the tags are split across arbitrary chunk boundaries. The raw text (with tags)
/// is still accumulated separately for <see cref="UniversalLlmRouter.ExtractFallbackToolCalls"/>.
/// </summary>
public sealed class StreamingToolCallTagFilter
{
    private const string OpenTag = "<tool_call>";
    private const string CloseTag = "</tool_call>";
    private readonly StringBuilder _pending = new();
    private bool _insideToolCall;

    public string Push(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return string.Empty;
        _pending.Append(delta);
        var output = new StringBuilder();

        while (_pending.Length > 0)
        {
            var s = _pending.ToString();
            if (_insideToolCall)
            {
                var closeIdx = s.IndexOf(CloseTag, StringComparison.OrdinalIgnoreCase);
                if (closeIdx >= 0)
                {
                    _pending.Remove(0, closeIdx + CloseTag.Length);
                    _insideToolCall = false;
                    continue;
                }
                if (_pending.Length > CloseTag.Length)
                    _pending.Remove(0, _pending.Length - CloseTag.Length);
                break;
            }
            else
            {
                var openIdx = s.IndexOf(OpenTag, StringComparison.OrdinalIgnoreCase);
                if (openIdx >= 0)
                {
                    if (openIdx > 0) output.Append(s[..openIdx]);
                    _pending.Remove(0, openIdx + OpenTag.Length);
                    _insideToolCall = true;
                    continue;
                }
                var lastLt = s.LastIndexOf('<');
                if (lastLt >= 0 && s.Length - lastLt < OpenTag.Length)
                {
                    if (lastLt > 0)
                    {
                        output.Append(s[..lastLt]);
                        _pending.Remove(0, lastLt);
                    }
                    break;
                }
                output.Append(s);
                _pending.Clear();
            }
        }

        return output.ToString();
    }

    public string Flush()
    {
        if (_insideToolCall || _pending.Length == 0)
        {
            _pending.Clear();
            return string.Empty;
        }
        var rest = _pending.ToString();
        _pending.Clear();
        return rest;
    }
}
