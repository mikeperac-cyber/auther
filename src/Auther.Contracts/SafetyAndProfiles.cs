namespace Auther.Contracts;

public enum SafetyMode
{
    VoiceAuto,
    ConfirmEvery,
    TutorOnly
}

public enum ProviderKind
{
    OpenAiCompatible,
    Ollama,
    LmStudio,
    LlamaCpp,
    Gemini,
    AnthropicCompatible,
    OpenRouter
}

public enum TtsBackend
{
    KokoroLocalNeural,
    ElevenLabs,
    OpenAiCompatible,
    WindowsSpeech
}

public sealed record VoiceOption(
    string Id,
    string DisplayName,
    string Subtitle,
    string Accent,
    string Gender,
    TtsBackend Backend,
    string AccentHex,
    string SampleLine);

public static class VoiceCatalog
{
    public static IReadOnlyList<VoiceOption> KokoroVoices { get; } =
    [
        new("af_heart", "Heart", "Warm, expressive flagship", "US", "Female", TtsBackend.KokoroLocalNeural, "#FF6B8A", "Hi, I'm Heart. Ready to help you navigate, draw, and get things done."),
        new("blend:heart+bella", "Auther Velvet", "Signature warm studio blend", "US", "Female", TtsBackend.KokoroLocalNeural, "#C084FC", "Hey there, I'm Velvet — Auther's custom blended studio voice."),
        new("af_bella", "Bella", "Clear, bright & friendly", "US", "Female", TtsBackend.KokoroLocalNeural, "#F472B6", "Hi, I'm Bella! Crisp, upbeat, and ready to walk you through anything."),
        new("af_nicole", "Nicole", "Smooth, calm & relaxed", "US", "Female", TtsBackend.KokoroLocalNeural, "#A78BFA", "Hello, I'm Nicole. Smooth and unhurried for focused sessions."),
        new("af_sarah", "Sarah", "Natural conversationalist", "US", "Female", TtsBackend.KokoroLocalNeural, "#FB7185", "Hey, I'm Sarah. Let's take a look at what's on your screen."),
        new("af_nova", "Nova", "Modern, poised assistant", "US", "Female", TtsBackend.KokoroLocalNeural, "#38BDF8", "I'm Nova. Fast, clear, and built for everyday desktop flow."),
        new("af_sky", "Sky", "Light, airy & energetic", "US", "Female", TtsBackend.KokoroLocalNeural, "#60A5FA", "Hey! I'm Sky — bright, quick, and ready to jump right in."),
        new("am_michael", "Michael", "Deep, warm & confident", "US", "Male", TtsBackend.KokoroLocalNeural, "#34D399", "Hey, I'm Michael. Steady, warm, and ready whenever you need me."),
        new("blend:michael+george", "Auther Atlas", "Transatlantic studio blend", "US/UK", "Male", TtsBackend.KokoroLocalNeural, "#2DD4BF", "Hello, I'm Atlas — a balanced studio blend for clear explanations."),
        new("am_fenrir", "Fenrir", "Rich, expressive narrator", "US", "Male", TtsBackend.KokoroLocalNeural, "#F59E0B", "I'm Fenrir. Expressive and clear for deep dives and walkthroughs."),
        new("am_adam", "Adam", "Crisp, steady studio voice", "US", "Male", TtsBackend.KokoroLocalNeural, "#818CF8", "Hi, I'm Adam. Direct, clear, and easy on the ears."),
        new("am_puck", "Puck", "Lively, witty companion", "US", "Male", TtsBackend.KokoroLocalNeural, "#FBBF24", "Hey! I'm Puck. Let's make your workflow way faster."),
        new("bf_emma", "Emma", "Refined British warmth", "UK", "Female", TtsBackend.KokoroLocalNeural, "#F9A8D4", "Hello, I'm Emma. Lovely to meet you — what shall we tackle first?"),
        new("bm_george", "George", "Smooth British authority", "UK", "Male", TtsBackend.KokoroLocalNeural, "#6EE7B7", "Good day, I'm George. Clear, composed, and ready to assist.")
    ];

    public static IReadOnlyList<VoiceOption> ElevenLabsVoices { get; } =
    [
        new("9BWtsMINqrJLrRacOk9x", "Aria", "Expressive, warm studio female", "US", "Female", TtsBackend.ElevenLabs, "#C084FC", "Hi, I'm Aria on ElevenLabs Flash. Ultra-natural and responsive."),
        new("EXAVITQu4vr4xnSDxMaL", "Sarah", "Soft, conversational female", "US", "Female", TtsBackend.ElevenLabs, "#F472B6", "Hey, I'm Sarah. Calm, natural, and conversational."),
        new("21m00Tcm4TlvDq8ikWAM", "Rachel", "Polished studio narrator", "US", "Female", TtsBackend.ElevenLabs, "#38BDF8", "Hello, I'm Rachel. Crisp studio delivery with zero friction."),
        new("CwhRBWXzGAHq8TQ4Fs17", "Roger", "Confident, smooth male", "US", "Male", TtsBackend.ElevenLabs, "#34D399", "Hey, I'm Roger. Smooth, confident, and ready to work."),
        new("IKne3meq5aSn9XLyUdCD", "Charlie", "Relaxed, natural male", "AU", "Male", TtsBackend.ElevenLabs, "#FBBF24", "Hey there, I'm Charlie. Easygoing and ready to help out."),
        new("JBFqnCBsd6RMkjVDRZzb", "George", "Warm British storyteller", "UK", "Male", TtsBackend.ElevenLabs, "#60A5FA", "Hello, I'm George. Rich British studio clarity."),
        new("TX3LPaxmHKxFdv7VOQHJ", "Liam", "Articulate young male", "US", "Male", TtsBackend.ElevenLabs, "#818CF8", "Hi, I'm Liam. Energetic, crisp, and ready to go.")
    ];

    public static IReadOnlyList<VoiceOption> OpenAiVoices { get; } =
    [
        new("coral", "Coral", "Warm, natural & expressive", "US", "Female", TtsBackend.OpenAiCompatible, "#FB7185", "Hi, I'm Coral. Warm, expressive, and natural."),
        new("sage", "Sage", "Calm, articulate guide", "US", "Female", TtsBackend.OpenAiCompatible, "#34D399", "Hello, I'm Sage. Thoughtful, clear, and steady."),
        new("ash", "Ash", "Crisp, grounded male", "US", "Male", TtsBackend.OpenAiCompatible, "#60A5FA", "Hey, I'm Ash. Direct, crisp, and conversational."),
        new("ballad", "Ballad", "Smooth, expressive tone", "UK", "Male", TtsBackend.OpenAiCompatible, "#A78BFA", "Hello, I'm Ballad. Expressive and engaging."),
        new("verse", "Verse", "Dynamic, vibrant male", "US", "Male", TtsBackend.OpenAiCompatible, "#F59E0B", "Hey! I'm Verse — energetic and clear."),
        new("nova", "Nova", "Bright, friendly female", "US", "Female", TtsBackend.OpenAiCompatible, "#38BDF8", "Hi, I'm Nova. Fast, bright, and helpful."),
        new("alloy", "Alloy", "Balanced, neutral studio", "US", "Neutral", TtsBackend.OpenAiCompatible, "#94A3B8", "Hello, I'm Alloy. Clean and balanced."),
        new("onyx", "Onyx", "Deep, resonant male", "US", "Male", TtsBackend.OpenAiCompatible, "#818CF8", "I'm Onyx. Deep, steady, and authoritative."),
        new("shimmer", "Shimmer", "Soft, radiant female", "US", "Female", TtsBackend.OpenAiCompatible, "#F472B6", "Hi, I'm Shimmer. Gentle and crystal clear.")
    ];

    public static IReadOnlyList<VoiceOption> GetForBackend(TtsBackend backend) => backend switch
    {
        TtsBackend.KokoroLocalNeural => KokoroVoices,
        TtsBackend.ElevenLabs => ElevenLabsVoices,
        TtsBackend.OpenAiCompatible => OpenAiVoices,
        _ => []
    };

    public static VoiceOption? Find(TtsBackend backend, string? id) =>
        GetForBackend(backend).FirstOrDefault(v => v.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}

public enum VoiceState
{
    Idle,
    Listening,
    Dictating,
    Thinking,
    Speaking,
    Error
}

public enum NotchActivityPhase
{
    Idle,
    Listening,
    Dictating,
    Thinking,
    Speaking,
    Drawing,
    Guiding,
    AgentWorking,
    ApprovalWaiting
}

public sealed record ProviderProfile
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public ProviderKind Kind { get; init; } = ProviderKind.OpenAiCompatible;
    public required string BaseUrl { get; init; }
    public required string ModelId { get; init; }
    public bool SupportsNativeTools { get; init; } = true;
    public bool CompactPromptMode { get; init; }
    public bool SupportsVision { get; init; } = true;
    public bool SupportsRealtimeVoice { get; init; }
    public int MaxImageEdgePx { get; init; } = 1280;
    public Dictionary<string, string> CustomHeaders { get; init; } = new();
    public string SecretKeyId => $"provider:{Id}";
}

public sealed record DiscoveredServer(
    string Name,
    ProviderKind Kind,
    string BaseUrl,
    IReadOnlyList<string> Models);

public sealed record AudioConfig
{
    public TtsBackend TtsBackend { get; init; } = TtsBackend.KokoroLocalNeural;
    public string KokoroVoiceId { get; init; } = "af_heart";
    public string ElevenLabsVoiceId { get; init; } = "9BWtsMINqrJLrRacOk9x";
    public string ElevenLabsModel { get; init; } = "eleven_flash_v2_5";
    public string LocalVoiceName { get; init; } = "";
    public double SpeechRate { get; init; } = 1.04;
    public string TtsBaseUrl { get; init; } = "https://api.openai.com/v1";
    public string TtsModel { get; init; } = "gpt-4o-mini-tts";
    public string TtsVoice { get; init; } = "coral";
    public string VoiceStylePrompt { get; init; } = "Speak warmly, naturally, and concisely like a sharp human desktop companion.";
    public string SttBaseUrl { get; init; } = "https://api.openai.com/v1";
    public string SttModel { get; init; } = "whisper-1";
    public bool PreferLocalWhisperStt { get; init; } = true;
    public int MicDeviceIndex { get; init; } = 0;
    public string Language { get; init; } = "en";
    public bool DrawingFoleyEnabled { get; init; } = true;
    public bool AutoCleanupDictation { get; init; } = true;
    public double VadSilenceThreshold { get; init; } = 0.018;
    public int VadSilenceDurationMs { get; init; } = 900;
}

public sealed record AppPreferences
{
    public bool ExcludeFromCapture { get; init; } = true;
    public bool FullscreenGuard { get; init; } = true;
    public string CursorColorHex { get; init; } = "#FF3B30";
    public bool HideCursor { get; init; } = false;
    /// <summary>Comma-separated custom vocabulary biasing dictation STT (names, jargon, product terms).</summary>
    public string DictationCustomWords { get; init; } = string.Empty;
}
