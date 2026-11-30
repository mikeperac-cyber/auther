using Auther.Agents;
using Auther.App.Windows;
using Auther.Contracts;
using Auther.Core.Browser;
using Auther.Core.Dictation;
using Auther.Core.Llm;
using Auther.Core.Mcp;
using Auther.Core.OneBrain;
using Auther.Core.Safety;
using Auther.Core.Storage;
using Auther.Drawing;
using Auther.Drawing3D;
using Auther.Platform;
using Microsoft.UI.Xaml;

namespace Auther.App;

public sealed partial class App : Application
{
    public AutherDatabase Database { get; }
    public WindowsCredentialStore Secrets { get; }
    public DxgiScreenCaptureService Capture { get; }
    public WindowsUiaService Uia { get; }
    public WindowsScreenReaderService ScreenReader { get; }
    public Win32InputService Input { get; }
    public WindowsScrollFollower ScrollFollower { get; }
    public WasapiAudioService Audio { get; }
    public LocalWhisperSttService LocalStt { get; }
    public DrawingFoleySynthesizer Foley { get; }
    public ScreenDrawingOverlay Overlay { get; }
    public DaVinciStudioRenderer Studio3D { get; }
    public UniversalLlmRouter LlmRouter { get; }
    public SafetyPolicyEngine Safety { get; }
    public McpClientManager Mcp { get; }
    public BrowserBridgeServer BrowserBridge { get; }
    public DesktopToolExecutor ToolExecutor { get; }
    public OneBrainSession OneBrain { get; }
    public DictationController Dictation { get; }
    public JobWorkspaceManager Workspaces { get; }
    public AutonomousJobRunner Jobs { get; }
    public RoutineScheduler Routines { get; }
    public GlobalHotkeyService Hotkeys { get; }
    public SystemTrayService Tray { get; }

    public ProviderProfile ActiveProfile { get; set; }
    public AppPreferences Preferences { get; private set; }
    public CompanionCursorWindow? CompanionCursor { get; private set; }
    public DrawingOverlayWindow? DrawingOverlay { get; private set; }
    public InkNotepadWindow? InkNotepad { get; private set; }

    private ArcNotchWindow? _notchWindow;
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _wakeEvent;
    private CancellationTokenSource? _wakeLoopCts;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogCrash("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanupResources();

        Database = new AutherDatabase();
        Secrets = new WindowsCredentialStore();
        Capture = new DxgiScreenCaptureService();
        Uia = new WindowsUiaService();
        ScreenReader = new WindowsScreenReaderService(Capture, Uia);
        Input = new Win32InputService();
        ScrollFollower = new WindowsScrollFollower();
        Audio = new WasapiAudioService();
        LocalStt = new LocalWhisperSttService();
        Foley = new DrawingFoleySynthesizer();
        Overlay = new ScreenDrawingOverlay(Capture, ScrollFollower, Foley);
        Studio3D = new DaVinciStudioRenderer();
        LlmRouter = new UniversalLlmRouter(Secrets);
        Safety = new SafetyPolicyEngine();
        Mcp = new McpClientManager(Database, Secrets);
        BrowserBridge = new BrowserBridgeServer();
        ToolExecutor = new DesktopToolExecutor(Capture, Uia, Input, Overlay, Studio3D, Safety, Mcp, BrowserBridge, Database, ScreenReader);
        OneBrain = new OneBrainSession(LlmRouter, ToolExecutor, Capture, Uia, Audio, Secrets, Database, ScreenReader);
        Dictation = new DictationController(Audio, Input, Uia, Secrets, Database, LocalStt);
        Workspaces = new JobWorkspaceManager();
        Jobs = new AutonomousJobRunner(Database, Workspaces, LlmRouter, ToolExecutor, OneBrain);
        Routines = new RoutineScheduler(Database, OnRoutineDueAsync, autoStart: true);
        Hotkeys = new GlobalHotkeyService();
        Tray = new SystemTrayService();

        ActiveProfile = EnsureDefaultProfile();
        Preferences = Database.LoadAppPreferences();
        OneBrain.AudioConfig = Database.LoadAudioConfig();
        Audio.InputDeviceIndex = OneBrain.AudioConfig.MicDeviceIndex;
        Foley.Enabled = OneBrain.AudioConfig.DrawingFoleyEnabled;
    }

    public void SaveAudioConfig(AudioConfig config)
    {
        OneBrain.AudioConfig = config;
        Audio.InputDeviceIndex = config.MicDeviceIndex;
        Foley.Enabled = config.DrawingFoleyEnabled;
        Database.SaveAudioConfig(config);
    }

    public void SavePreferences(AppPreferences prefs)
    {
        Preferences = prefs;
        Database.SaveAppPreferences(prefs);
        _notchWindow?.ApplyCaptureAffinity();
    }

    public string? GetActiveTtsApiKey(AudioConfig? config = null)
    {
        var cfg = config ?? OneBrain.AudioConfig;
        if (cfg.TtsBackend == TtsBackend.ElevenLabs)
            return Secrets.ReadSecret("audio:elevenlabs");
        if (cfg.TtsBackend == TtsBackend.OpenAiCompatible)
            return Secrets.ReadSecret("audio:tts") ?? Secrets.ReadSecret(ActiveProfile.SecretKeyId);
        return null;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Single-instance guard: if a healthy Auther instance is already visible on this desktop
        // (or just started within the last 3 seconds), wake its Dynamic Island and exit.
        // If a stale/windowless/other-desktop ghost process is holding the mutex, terminate it and launch cleanly.
        _singleInstanceMutex = new Mutex(initiallyOwned: true, name: "Local\\AutherDesktopSingleInstanceMutex", out var createdNew);
        if (!createdNew)
        {
            var others = System.Diagnostics.Process.GetProcessesByName("Auther.App")
                .Where(p => p.Id != Environment.ProcessId)
                .ToList();
            try
            {
                var hasHealthyOther = others.Any(p =>
                {
                    try
                    {
                        return p.MainWindowHandle != nint.Zero ||
                               (DateTime.Now - p.StartTime) < TimeSpan.FromSeconds(3);
                    }
                    catch { return false; }
                });

                if (hasHealthyOther)
                {
                    try
                    {
                        using var existingWake = EventWaitHandle.OpenExisting("Local\\AutherDesktopWakeEvent");
                        existingWake.Set();
                    }
                    catch { }
                    Exit();
                    return;
                }

                // Clean up any stale windowless/hidden ghost processes so user launches always succeed
                foreach (var z in others)
                {
                    try { z.Kill(entireProcessTree: true); z.WaitForExit(1500); } catch { }
                }
            }
            finally
            {
                foreach (var p in others)
                {
                    try { p.Dispose(); } catch { }
                }
            }

            try { _singleInstanceMutex.Dispose(); } catch { }
            _singleInstanceMutex = new Mutex(initiallyOwned: true, name: "Local\\AutherDesktopSingleInstanceMutex", out _);
        }

        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\AutherDesktopWakeEvent");
        _wakeLoopCts = new CancellationTokenSource();
        _ = Task.Run(() => ListenForExternalWake(_wakeLoopCts.Token));

        try { BrowserBridge.Start(); } catch { }
        try { ScrollFollower.Start(); } catch { }
        try { Hotkeys.Start(); } catch { }
        try { Tray.Start(); } catch { }
        Studio3D.TryInitializeGpu();

        // 1. Full-screen animated pen & reading spotlight overlay (click-through, hidden until marks exist)
        DrawingOverlay = new DrawingOverlayWindow(this);

        // 2. Floating VSync Companion Cursor Agent (click-through)
        CompanionCursor = new CompanionCursorWindow(this);
        CompanionCursor.SetCursorColor(Preferences.CursorColorHex);
        CompanionCursor.Activate();
        if (Preferences.HideCursor) CompanionCursor.SetHidden(true);

        // 3. Interactive Top-Center Dynamic Island (main app shell window)
        _notchWindow = new ArcNotchWindow(this);
        _notchWindow.Closed += (_, _) =>
        {
            CleanupResources();
            try { CompanionCursor?.Close(); } catch { }
            try { DrawingOverlay?.Close(); } catch { }
            try { InkNotepad?.Close(); } catch { }
            Exit();
            Environment.Exit(0);
        };
        _notchWindow.Activate();

        ToolExecutor.CursorActionRequested += (_, act) =>
            CompanionCursor.DispatcherQueue.TryEnqueue(() => CompanionCursor.FlyToNormalizedTarget(act.Target, act.Label));

        ToolExecutor.NotepadCommand += (_, cmd) =>
            _notchWindow.DispatcherQueue.TryEnqueue(() => HandleNotepadCommand(cmd.Action, cmd.Title, cmd.Markdown, cmd.Append));

        ToolExecutor.SpawnAgentRequested += (_, info) =>
            _notchWindow.DispatcherQueue.TryEnqueue(() =>
            {
                var title = info.Goal.Length > 40 ? info.Goal[..40] + "…" : info.Goal;
                var parentDepth = info.ParentJobId is null ? 0
                    : Jobs.ListJobs().FirstOrDefault(j => j.JobId == info.ParentJobId)?.SpawnDepth ?? 0;
                _ = Jobs.StartJobAsync(ActiveProfile, title, info.Goal, OneBrain.SafetyMode, spawnDepth: parentDepth + 1);
            });

        Tray.ActionInvoked += (_, action) =>
            _notchWindow.DispatcherQueue.TryEnqueue(() => HandleTrayAction(action));

        Hotkeys.DictationKeyChanged += (_, isDown) =>
        {
            // Never block WH_KEYBOARD_LL hook thread (Windows removes hooks exceeding ~300ms)
            _ = Task.Run(async () =>
            {
                try { await Dictation.HandleHotkeyAsync(isDown, OneBrain.AudioConfig); }
                catch (Exception ex) { LogCrash("DictationHotkey", ex); }
            });
        };
        Hotkeys.EscapeTriggered += (_, _) =>
        {
            _ = Task.Run(() =>
            {
                try
                {
                    _notchWindow?.DispatcherQueue.TryEnqueue(() => _notchWindow.CancelActiveReading());
                    Audio.StopSpeaking();
                    Overlay.Clear();
                }
                catch { }
            });
        };

        // Background auto-discovery of local LLM servers + warmup of Kokoro-82M TTS & Whisper.cpp STT
        _ = Task.Run(AutoDiscoverLocalServerAsync);
        _ = Task.Run(() => Audio.WarmupLocalNeuralAsync());
        _ = Task.Run(() => LocalStt.WarmupAsync(OneBrain.AudioConfig.Language));
    }

    private void HandleTrayAction(string action)
    {
        switch (action)
        {
            case "open":
                _notchWindow?.OpenAndFocusSheet();
                break;
            case "read_screen":
                _notchWindow?.TriggerReadScreenAloud();
                break;
            case "new_notepad":
                OpenAndWriteInkNotepad("Auther Ink Note", string.Empty, append: false);
                break;
            case "work_shelf":
                _notchWindow?.OpenWorkShelfWindow();
                break;
            case "voice_studio":
                _notchWindow?.OpenSettingsWindow("voice");
                break;
            case "settings":
                _notchWindow?.OpenSettingsWindow();
                break;
            case "quit":
                CleanupResources();
                Exit();
                Environment.Exit(0);
                break;
        }
    }

    private void ListenForExternalWake(CancellationToken ct)
    {
        try
        {
            var handles = new WaitHandle[] { _wakeEvent!, ct.WaitHandle };
            while (!ct.IsCancellationRequested)
            {
                var idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                    _notchWindow?.DispatcherQueue.TryEnqueue(() => _notchWindow.OpenAndFocusSheet());
                else
                    break;
            }
        }
        catch { }
    }

    private void CleanupResources()
    {
        try { _wakeLoopCts?.Cancel(); } catch { }
        try { Tray.Dispose(); } catch { }
        try { Hotkeys.Dispose(); } catch { }
        try { ScrollFollower.Dispose(); } catch { }
        try { LocalStt.Dispose(); } catch { }
        try { Audio.Dispose(); } catch { }
        try { _wakeEvent?.Dispose(); } catch { }
        try { _singleInstanceMutex?.Dispose(); } catch { }
    }

    public void OpenAndWriteInkNotepad(string title, string markdown, bool append = false)
    {
        HandleNotepadCommand("open", title, markdown, append);
    }

    private void HandleNotepadCommand(string action, string title, string markdown, bool append)
    {
        if (action.Equals("close", StringComparison.OrdinalIgnoreCase))
        {
            InkNotepad?.Close();
            InkNotepad = null;
            return;
        }

        if (InkNotepad is null)
        {
            InkNotepad = new InkNotepadWindow(this);
            InkNotepad.Closed += (_, _) => InkNotepad = null;
        }
        InkNotepad.Activate();
        if (!string.IsNullOrWhiteSpace(markdown))
            _ = InkNotepad.WriteAnimatedAsync(title, markdown, append || action.Equals("append", StringComparison.OrdinalIgnoreCase));
    }

    private async Task AutoDiscoverLocalServerAsync()
    {
        try
        {
            var found = await LlmRouter.ProbeLocalServersAsync();
            if (found.Count == 0 || found[0].Models.Count == 0) return;

            var best = found[0];
            var isUsingLocal = UniversalLlmRouter.IsOllamaProfile(ActiveProfile) ||
                               ActiveProfile.Id == "local-ollama";
            if (isUsingLocal)
            {
                var currentExists = best.Models.Any(m => m.Equals(ActiveProfile.ModelId, StringComparison.OrdinalIgnoreCase));
                var chosenModel = currentExists
                    ? ActiveProfile.ModelId
                    : UniversalLlmRouter.PickBestOllamaModel(best.Models);

                ActiveProfile = ActiveProfile with
                {
                    Name = best.Name,
                    Kind = best.Kind,
                    BaseUrl = best.BaseUrl,
                    ModelId = chosenModel
                };
                Database.SaveProfile(ActiveProfile);
                _ = await LlmRouter.GetCapabilitiesAsync(ActiveProfile);
                _notchWindow?.DispatcherQueue.TryEnqueue(() => _notchWindow.RefreshActiveModelDisplay());
            }
        }
        catch { }
    }

    private ProviderProfile EnsureDefaultProfile()
    {
        var existing = Database.LoadProfiles();
        if (existing.Count > 0) return existing[0];

        var ollama = new ProviderProfile
        {
            Id = "local-ollama",
            Name = "Ollama (Local)",
            Kind = ProviderKind.Ollama,
            BaseUrl = "http://localhost:11434/v1",
            ModelId = "qwen3.5:4b",
            SupportsNativeTools = true,
            SupportsVision = true
        };
        Database.SaveProfile(ollama);
        return ollama;
    }

    private async Task OnRoutineDueAsync(AgentRoutine routine)
    {
        await Jobs.StartJobAsync(ActiveProfile, routine.Name, routine.GoalPrompt, OneBrain.SafetyMode);
    }

    private static void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        LogCrash($"Xaml.UnhandledException: {e.Message}", e.Exception);
        e.Handled = true;
    }

    private static void LogCrash(string source, Exception? ex)
    {
        try
        {
            var logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Auther",
                "auther-crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.AppendAllText(logPath, $"[{DateTimeOffset.UtcNow:O}] [{source}]\n{ex}\n\n");
        }
        catch { }
    }
}
