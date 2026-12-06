namespace Auther.Contracts;

public interface ISecretStore
{
    void SaveSecret(string keyId, string secretValue);
    string? ReadSecret(string keyId);
    void DeleteSecret(string keyId);
}

public interface IScreenCaptureService
{
    DisplayInfo GetPrimaryDisplay();
    /// <summary>Display under the mouse cursor (fallback: primary). Agent perception/actions target this display.</summary>
    DisplayInfo GetActiveDisplay();
    IReadOnlyList<DisplayInfo> GetDisplays();
    Task<(string Base64Jpeg, int Width, int Height, DisplayInfo Display)> CaptureScreenAsync(
        int maxEdgePx = 1280,
        CancellationToken ct = default);
}

public interface IUiaService
{
    ForegroundSignature GetForegroundSignature();
    IReadOnlyList<UiaElementInfo> GetInteractiveControls(DisplayInfo display, int maxControls = 40);
    string? ReadFocusedTextValue();
}

public interface IScreenReaderService
{
    Task<ScreenReadingSnapshot> ReadScreenAsync(CancellationToken ct = default);
    /// <summary>Read a new screen observation even when a recent cached snapshot is available.</summary>
    Task<ScreenReadingSnapshot> ReadFreshScreenAsync(CancellationToken ct = default) => ReadScreenAsync(ct);
    Task<NormalizedRect?> FindTextBoundsAsync(string query, CancellationToken ct = default);
}

public interface IInputService
{
    NormalizedPoint GetCursorNormalized(DisplayInfo display);
    void ClickAt(NormalizedPoint norm, DisplayInfo display, string button = "left");
    void DragAndDrop(NormalizedPoint from, NormalizedPoint to, DisplayInfo display);
    void TypeText(string text);
    void SendHotkeys(IReadOnlyList<string> keys);
    void Scroll(DisplayInfo display, NormalizedPoint? hoverAt, string direction, int notches);
    bool OpenOrFocusApp(string appName, IReadOnlyList<string>? args = null);
    bool SwitchWindow(string mode, string? target = null);
}

public interface ILocalSttService : IDisposable
{
    event EventHandler<string>? StatusChanged;
    string Status { get; }
    bool IsReady { get; }
    Task WarmupAsync(string language = "en", CancellationToken ct = default);
    Task<string> TranscribeWavAsync(byte[] wavBytes, string language = "en", string? prompt = null, CancellationToken ct = default);
}

public interface IAudioService : IDisposable
{
    event EventHandler<float>? MicLevelChanged;
    event EventHandler<bool>? SpeakingStateChanged;
    /// <summary>Raised with the text of each utterance as it starts playing (drives live captions).</summary>
    event EventHandler<string>? UtteranceStarted;
    event EventHandler<string>? VoiceEngineStatusChanged;
    string VoiceEngineStatus { get; }
    bool IsLocalNeuralReady { get; }
    int InputDeviceIndex { get; set; }
    /// <summary>WaveOut output device (-1 = Windows default).</summary>
    int OutputDeviceIndex { get; set; }
    Task WarmupLocalNeuralAsync(CancellationToken ct = default);
    Task<byte[]> CaptureSpeechWavAsync(AudioConfig config, CancellationToken ct = default);
    void StartRecording();
    byte[] StopRecordingWav();
    Task SpeakAsync(string text, AudioConfig config, string? apiKey = null, CancellationToken ct = default);
    void EnqueueSpeech(string sentence, AudioConfig config, string? apiKey = null);
    IReadOnlyList<string> GetInstalledVoiceNames();
    void StopSpeaking();
    void PlayChime(string chimeKind);
}

public sealed record McpServerConfig(
    string Id,
    string Name,
    string Transport, // "stdio" | "http"
    string EndpointOrCommand,
    IReadOnlyList<string> Args,
    Dictionary<string, string> Env,
    bool Enabled = true);

public sealed record McpToolDescriptor(
    string ServerId,
    string ToolName,
    string Description,
    string InputSchemaJson,
    bool? ReadOnlyHint,
    bool? DestructiveHint);

public interface IMcpClientManager : IAsyncDisposable
{
    Task<IReadOnlyList<McpToolDescriptor>> RefreshToolsAsync(CancellationToken ct = default);
    IReadOnlyList<McpToolDescriptor> GetCachedTools();
    bool IsToolAllowlisted(string serverId, string toolName);
    void SetToolAllowlist(string serverId, string toolName, bool allowed);
    Task<(bool Success, string Output)> InvokeToolAsync(
        string serverId,
        string toolName,
        string argumentsJson,
        CancellationToken ct = default);
}

public interface IBrowserBridge : IAsyncDisposable
{
    bool IsExtensionConnected { get; }
    Task<string> ExecuteAsync(string operation, string payloadJson, CancellationToken ct = default);
}
