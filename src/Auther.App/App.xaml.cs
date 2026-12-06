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
using System.Collections.Concurrent;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT.Interop;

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
    public TaskSuggestionService Suggestions { get; }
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

    // Push-to-talk voice session (Ctrl+Alt), HeyClicky-style: pill-only, never opens the window.
    private CancellationTokenSource? _pttCts;
    private Task<byte[]>? _pttCaptureTask;
    private long _pttStartMs;
    private bool _handsFreeActive;
    private CancellationTokenSource? _handsFreeCts;
    private readonly List<nint> _captureYieldHandles = new();
    private readonly ConcurrentDictionary<string, AgentJobStatus> _announcedJobStatus = new();
    private DispatcherQueueTimer? _fullscreenTimer;
    private bool _lastFullscreen;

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
        Dictation.CustomVocabularyProvider = () => Preferences?.DictationCustomWords ?? string.Empty;
        Workspaces = new JobWorkspaceManager();
        Jobs = new AutonomousJobRunner(Database, Workspaces, LlmRouter, ToolExecutor, OneBrain);
        Routines = new RoutineScheduler(Database, OnRoutineDueAsync, autoStart: true);
        Suggestions = new TaskSuggestionService(LlmRouter, Database);
        Hotkeys = new GlobalHotkeyService();
        Tray = new SystemTrayService();

        ActiveProfile = EnsureDefaultProfile();
        Preferences = Database.LoadAppPreferences();
        OneBrain.AudioConfig = Database.LoadAudioConfig();
        Audio.InputDeviceIndex = OneBrain.AudioConfig.MicDeviceIndex;
        Audio.OutputDeviceIndex = OneBrain.AudioConfig.OutputDeviceIndex;
        Foley.Enabled = OneBrain.AudioConfig.DrawingFoleyEnabled;
    }

    public void SaveAudioConfig(AudioConfig config)
    {
        OneBrain.AudioConfig = config;
        Audio.InputDeviceIndex = config.MicDeviceIndex;
        Audio.OutputDeviceIndex = config.OutputDeviceIndex;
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
            CompanionCursor.DispatcherQueue.TryEnqueue(() => CompanionCursor.FlyToNormalizedTarget(act.Target, act.Label, 1500, act.Display));

        ToolExecutor.NotepadCommand = (action, title, markdown, append) =>
            DispatchNotepadCommandAsync(action, title, markdown, append);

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
        Hotkeys.PushToTalkChanged += (_, isDown) => _ = HandlePushToTalkAsync(isDown);
        Hotkeys.TextModeToggled += (_, _) =>
            _notchWindow?.DispatcherQueue.TryEnqueue(() => _notchWindow.FocusTextComposer());
        Hotkeys.HandsFreeDictationToggled += (_, _) => _ = ToggleHandsFreeDictationAsync();

        // CaptureYield: hide Auther's own windows for the ~100ms screen capture so they never
        // appear in screenshots/OCR sent to the model (HeyClicky does the same).
        OneBrain.BeforeScreenCapture = HideOwnWindowsForCaptureAsync;
        OneBrain.AfterScreenCapture = ShowOwnWindowsAfterCaptureAsync;

        // Speech-paced drawing programs: say-lines go through the same natural TTS path.
        ToolExecutor.SpeakLineAsync = text => OneBrain.SpeakNaturallyAsync(text, ActiveProfile);

        // Clipboard-aware context + follow-up chips + pinned cursor.
        OneBrain.ClipboardTextProvider = async () =>
        {
            try
            {
                var view = global::Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
                return view.Contains(global::Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)
                    ? await view.GetTextAsync()
                    : null;
            }
            catch { return null; }
        };
        ToolExecutor.FollowupsRequested += (_, steps) =>
        {
            Audio.PlayChime("suggestion");
            var marks = Overlay.CurrentMarks.Select(m => m.Element).ToList();
            _notchWindow?.DispatcherQueue.TryEnqueue(() =>
            {
                if (!ShowFollowupChipsOnScreen(steps, marks)) _notchWindow.ShowFollowupChips(steps);
            });
        };
        ToolExecutor.PinCursorRequested += (_, pin) =>
        {
            Audio.PlayChime("pin");
            CompanionCursor?.DispatcherQueue.TryEnqueue(() => CompanionCursor.FlyToNormalizedTarget(pin.Target, pin.Label, pin.HoldMs, pin.Display));
        };
        // Speak-and-draw board: windows must be created on the UI thread; tools run off it.
        ToolExecutor.OpenBoard = title => RunOnUi(() =>
        {
            var board = new BoardWindow(this, title);
            _board = board;
            board.Activate();
            return (IOverlayCanvas)board.Board;
        });
        ToolExecutor.IsBoardOpen = () => _board?.IsOpen == true;
        OneBrain.SentenceSpeaking += (_, sentence) =>
        {
            if (Preferences?.CaptionsEnabled != true) return;
            SpokenCaptionAt = DateTimeOffset.UtcNow;
            SpokenCaption = sentence;
            Overlay.SetLiveCaption(sentence);
        };
        Audio.SpeakingStateChanged += (_, speaking) =>
        {
            if (speaking || SpokenCaption is not { } said) return;
            SpokenCaption = null;
            if (Overlay.CurrentLiveCaption == said) Overlay.SetLiveCaption(null);
        };
        Overlay.FrameUpdated += (_, _) => { if (_chips is not null && Overlay.CurrentMarks.Count == 0) CloseFollowupChips(); };
        // Guide click-to-advance: leave the low-level hook at once, then check the click on the UI thread.
        ScrollFollower.Clicked += (_, click) =>
        {
            if (OneBrain.ActiveGuideStep is null) return;
            _notchWindow?.DispatcherQueue.TryEnqueue(() => _ = OneBrain.OnUserClickAsync(ActiveProfile, click));
        };

        // Per-turn diagnostics: context timing, per-round stream latency, tool execution.
        OneBrain.TraceSink = msg => LogTraceLine(msg);

        // Spoken agent announcements (HeyClicky agent_announcements_voice_enabled parity).
        Jobs.JobUpdated += OnJobUpdatedForAnnouncement;

        StartFullscreenGuard();

        // Background auto-discovery of local LLM servers + warmup of Kokoro-82M TTS & Whisper.cpp STT
        _ = Task.Run(AutoDiscoverLocalServerAsync);
        _ = Task.Run(() => Audio.WarmupLocalNeuralAsync());
        _ = Task.Run(() => LocalStt.WarmupAsync(OneBrain.AudioConfig.Language));

        // Proactive screen awareness: keep OCR context warm so spoken requests already "see" the screen.
        _ = ScreenWarmLoopAsync();
    }

    /// <summary>Periodically refreshes the warm screen-reading snapshot while the app is idle.</summary>
    private async Task ScreenWarmLoopAsync()
    {
        try { await Task.Delay(8000); } catch { return; }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        while (await timer.WaitForNextTickAsync())
        {
            try
            {
                if (OneBrain.IsTurnActive || _handsFreeActive || _pttCaptureTask is not null) continue;
                await OneBrain.WarmScreenContextAsync();
            }
            catch { }
        }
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
        RunNotepadSideEffects(HandleNotepadCommand("open", title, markdown, append));
    }

    private Task DispatchNotepadCommandAsync(string action, string title, string markdown, bool append)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = _notchWindow?.DispatcherQueue;
        if (dispatcher is null || !dispatcher.TryEnqueue(() =>
        {
            Action? effects;
            try
            {
                effects = HandleNotepadCommand(action, title, markdown, append);
                completion.TrySetResult(true);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
                return;
            }

            RunNotepadSideEffects(effects);
        }))
        {
            completion.TrySetException(new InvalidOperationException("The notepad UI dispatcher rejected the update."));
        }
        return completion.Task;
    }

    private BoardWindow? _board;
    private FollowupChipsWindow? _chips;

    /// <summary>Shows follow-up chips below the latest screen marks; false when nothing is drawn.</summary>
    private bool ShowFollowupChipsOnScreen(IReadOnlyList<string> steps, IReadOnlyList<DrawElement> marks)
    {
        var lastName = marks.LastOrDefault(m => m.Surface == DrawSurface.Screen)?.DisplayName;
        var display = Capture.GetDisplays().FirstOrDefault(d => d.DeviceName.Equals(lastName, StringComparison.OrdinalIgnoreCase))
            ?? Capture.GetActiveDisplay();
        if (_notchWindow is null || FollowupPlacement.Anchor(marks, display.DeviceName) is not { } anchor) return false;
        _chips?.Close();
        var chips = new FollowupChipsWindow(steps, anchor, display, _notchWindow.SubmitPromptAsync);
        _chips = chips;
        chips.Closed += (_, _) => { if (ReferenceEquals(_chips, chips)) _chips = null; };
        return true;
    }

    /// <summary>On-screen chips go away with the drawing they sit under, and when the user asks something new.</summary>
    internal void CloseFollowupChips() => _notchWindow?.DispatcherQueue.TryEnqueue(() => _chips?.Close());
    /// <summary>Sentence currently captioned while spoken (only when captions are on), and when it started.</summary>
    public string? SpokenCaption { get; private set; }
    public DateTimeOffset SpokenCaptionAt { get; private set; }

    /// <summary>Runs <paramref name="create"/> on the notch window's UI thread and waits for the result.</summary>
    private T RunOnUi<T>(Func<T> create)
    {
        var dispatcher = _notchWindow?.DispatcherQueue ?? throw new InvalidOperationException("The UI isn't ready.");
        if (dispatcher.HasThreadAccess) return create();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(() =>
            {
                try { done.SetResult(create()); }
                catch (Exception ex) { done.SetException(ex); }
            }))
            throw new InvalidOperationException("The UI dispatcher rejected the request.");
        return done.Task.GetAwaiter().GetResult();
    }

    private Action? HandleNotepadCommand(string action, string title, string markdown, bool append)
    {
        if (action.Equals("close", StringComparison.OrdinalIgnoreCase))
        {
            var closing = InkNotepad;
            InkNotepad = null;
            closing?.Close();
            return null;
        }

        var notepad = InkNotepad;
        var wasVisible = notepad?.AppWindow.IsVisible ?? false;
        if (notepad is null)
        {
            notepad = new InkNotepadWindow(this);
            InkNotepad = notepad;
            notepad.Closed += (_, _) =>
            {
                if (ReferenceEquals(InkNotepad, notepad)) InkNotepad = null;
            };
        }

        var isAppend = append || action.Equals("append", StringComparison.OrdinalIgnoreCase);
        // Opening an empty note should leave any existing manual text untouched.
        var applyAsAppend = isAppend ||
            action.Equals("open", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(markdown);
        notepad.ApplyNote(title, markdown, applyAsAppend);
        if (!wasVisible || !isAppend) notepad.Activate();

        return string.IsNullOrEmpty(markdown) ? null : () => notepad.PlayNoteEffects(markdown);
    }

    private static void RunNotepadSideEffects(Action? effects)
    {
        try { effects?.Invoke(); }
        catch { }
    }

    private async Task AutoDiscoverLocalServerAsync()
    {
        try
        {
            // Retry a few times: Ollama may be started after Auther launches.
            IReadOnlyList<DiscoveredServer> found = [];
            for (var attempt = 0; attempt < 4 && found.Count == 0; attempt++)
            {
                if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(15));
                found = await LlmRouter.ProbeLocalServersAsync();
            }
            if (found.Count == 0 || found[0].Models.Count == 0) return;

            var best = found[0];
            var isUsingLocal = UniversalLlmRouter.IsOllamaProfile(ActiveProfile) ||
                               ActiveProfile.Id == "local-ollama";
            if (isUsingLocal)
            {
                var currentExists = best.Models.Any(m => m.Equals(ActiveProfile.ModelId, StringComparison.OrdinalIgnoreCase));
                // Preferred daily driver: qwen2.5vl:7b — best vision+tools fit for 8GB VRAM.
                var preferred = best.Models.FirstOrDefault(m =>
                    m.Equals("qwen2.5vl:7b", StringComparison.OrdinalIgnoreCase));
                var chosenModel = preferred
                    ?? (currentExists ? ActiveProfile.ModelId : UniversalLlmRouter.PickBestOllamaModel(best.Models));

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
                // Single-model invariant: eject every other resident Ollama model from VRAM,
                // then pre-load the chosen model so the first request skips load latency.
                _ = Task.Run(async () =>
                {
                    var ejected = await LlmRouter.UnloadOtherOllamaModelsAsync(best.BaseUrl, chosenModel);
                    LogTraceLine($"ollama unload others: {ejected} model(s) ejected");
                    var warmed = await LlmRouter.WarmupOllamaModelAsync(best.BaseUrl, chosenModel);
                    LogTraceLine($"ollama warmup {chosenModel}: {(warmed ? "loaded" : "failed")}");
                });
            }
            else if (best.Kind == ProviderKind.Ollama)
            {
                // On a cloud profile: eject ALL resident Ollama models — free the whole GPU.
                _ = LlmRouter.UnloadOtherOllamaModelsAsync(best.BaseUrl, string.Empty)
                    .ContinueWith(t => LogTraceLine($"ollama idle unload: {t.Result} model(s) ejected"), TaskContinuationOptions.OnlyOnRanToCompletion);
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

    /// <summary>
    /// Ctrl+Alt push-to-talk: pill-only voice turn — no window, screen captured every turn,
    /// spoken reply. Mirrors HeyClicky's talk binding and turn pipeline.
    /// </summary>
    private async Task HandlePushToTalkAsync(bool isDown)
    {
        try
        {
            if (isDown)
            {
                if (_pttCaptureTask is not null)
                {
                    try { _pttCts?.Cancel(); } catch { }
                    try { await _pttCaptureTask; } catch { }
                }
                _pttCts?.Dispose();
                _pttCts = new CancellationTokenSource();
                var ct = _pttCts.Token;
                _pttStartMs = Environment.TickCount64;
                Audio.StopSpeaking();
                Audio.PlayChime("wake");
                OneBrain.NotifyPhase(NotchActivityPhase.Listening);
                _pttCaptureTask = Task.Run(() => Audio.CaptureSpeechWavAsync(OneBrain.AudioConfig, ct));
                return;
            }

            var captureTask = _pttCaptureTask;
            _pttCaptureTask = null;
            if (captureTask is null) return;
            try { _pttCts?.Cancel(); } catch { }

            byte[] wav;
            try { wav = await captureTask; }
            catch (OperationCanceledException) { wav = Audio.StopRecordingWav(); }
            catch { wav = Array.Empty<byte>(); }
            var tCaptured = Environment.TickCount64;

            var transcript = wav.Length > 512
                ? await Dictation.TranscribeWavAsync(wav, OneBrain.AudioConfig)
                : string.Empty;
            var tTranscript = Environment.TickCount64;

            // HeyClicky: empty transcript returns silently to idle.
            if (string.IsNullOrWhiteSpace(transcript))
            {
                OneBrain.NotifyPhase(NotchActivityPhase.Idle);
                return;
            }

            // An explicit voice turn always gets a spoken reply, even if voice output is toggled off
            // for typed turns (HeyClicky typed_turns_respond_with_voice semantics inverted for PTT).
            var prevVoice = OneBrain.VoiceOutputEnabled;
            OneBrain.VoiceOutputEnabled = true;
            try
            {
                await OneBrain.AskAsync(ActiveProfile, transcript.Trim(), includeScreenContext: true, speakReply: true);
            }
            finally
            {
                OneBrain.VoiceOutputEnabled = prevVoice;
            }

            var tDone = Environment.TickCount64;
            LogTurnLatency("turn voice",
                ("transcript", tTranscript - tCaptured),
                ("capture+stt", tTranscript - _pttStartMs),
                ("total", tDone - _pttStartMs));
        }
        catch (Exception ex)
        {
            LogCrash("PushToTalk", ex);
            try { OneBrain.NotifyPhase(NotchActivityPhase.Idle); } catch { }
        }
    }

    /// <summary>Win double-tap: toggle hands-free dictation (VAD auto-stop, text lands in focused field).</summary>
    private async Task ToggleHandsFreeDictationAsync()
    {
        try
        {
            if (_handsFreeActive)
            {
                _handsFreeActive = false;
                try { _handsFreeCts?.Cancel(); } catch { }
                try { await Dictation.HandleHotkeyAsync(false, OneBrain.AudioConfig); } catch { }
                try { OneBrain.NotifyPhase(NotchActivityPhase.Idle); } catch { }
                return;
            }

            _handsFreeActive = true;
            _handsFreeCts?.Dispose();
            _handsFreeCts = new CancellationTokenSource();
            var ct = _handsFreeCts.Token;
            await Dictation.HandleHotkeyAsync(true, OneBrain.AudioConfig, ct);
            OneBrain.NotifyPhase(NotchActivityPhase.Dictating);

            _ = Task.Run(async () =>
            {
                try
                {
                    var silenceMs = 0;
                    var heardSpeech = false;
                    var cfg = OneBrain.AudioConfig;
                    void OnLevel(object? _, float rms)
                    {
                        if (rms >= cfg.VadSilenceThreshold) { heardSpeech = true; silenceMs = 0; }
                        else if (heardSpeech) silenceMs += 32;
                    }
                    Audio.MicLevelChanged += OnLevel;
                    try
                    {
                        var deadline = Environment.TickCount64 + 60_000;
                        while (!ct.IsCancellationRequested && Environment.TickCount64 < deadline)
                        {
                            if (heardSpeech && silenceMs >= cfg.VadSilenceDurationMs) break;
                            await Task.Delay(32, ct);
                        }
                    }
                    finally { Audio.MicLevelChanged -= OnLevel; }

                    if (!_handsFreeActive) return;
                    _handsFreeActive = false;
                    await Dictation.HandleHotkeyAsync(false, OneBrain.AudioConfig);
                    OneBrain.NotifyPhase(NotchActivityPhase.Idle);
                }
                catch { }
            });
        }
        catch (Exception ex) { LogCrash("HandsFreeDictation", ex); _handsFreeActive = false; }
    }

    private void StartFullscreenGuard()
    {
        _fullscreenTimer = _notchWindow?.DispatcherQueue.CreateTimer();
        if (_fullscreenTimer is null) return;
        _fullscreenTimer.Interval = TimeSpan.FromSeconds(1);
        _fullscreenTimer.IsRepeating = true;
        _fullscreenTimer.Tick += (_, _) =>
        {
            try
            {
                if (!Preferences.FullscreenGuard || _notchWindow is null) return;
                var hwnd = WindowNative.GetWindowHandle(_notchWindow);
                var fs = Win32WindowHelper.IsExclusiveFullscreenActive(hwnd);
                if (fs != _lastFullscreen)
                {
                    _lastFullscreen = fs;
                    _notchWindow.SetAmbientHidden(fs);
                }
            }
            catch { }
        };
        _fullscreenTimer.Start();
    }

    private async Task HideOwnWindowsForCaptureAsync()
    {
        try
        {
            _captureYieldHandles.Clear();
            void Add(Window? w)
            {
                if (w is null) return;
                try { _captureYieldHandles.Add(WindowNative.GetWindowHandle(w)); } catch { }
            }
            Add(_notchWindow);
            Add(CompanionCursor);
            Add(DrawingOverlay);
            Add(InkNotepad);
            if (_notchWindow is not null)
                foreach (var h in _notchWindow.GetAuxWindowHandles()) _captureYieldHandles.Add(h);
            foreach (var h in _captureYieldHandles) Win32WindowHelper.SetWindowVisible(h, false);
            await Task.Delay(70);
        }
        catch { }
    }

    private Task ShowOwnWindowsAfterCaptureAsync()
    {
        try { foreach (var h in _captureYieldHandles) Win32WindowHelper.SetWindowVisible(h, true); }
        catch { }
        _captureYieldHandles.Clear();
        return Task.CompletedTask;
    }

    private void OnJobUpdatedForAnnouncement(object? sender, AgentJobSnapshot job)
    {
        try
        {
            var isNew = !_announcedJobStatus.TryGetValue(job.JobId, out var prev);
            _announcedJobStatus[job.JobId] = job.Status;
            if (!isNew && prev == job.Status) return;

            var chime = job.Status switch
            {
                AgentJobStatus.Completed => "job_done",
                AgentJobStatus.Failed => "job_failed",
                AgentJobStatus.WaitingForApproval => "approval",
                _ => null
            };
            if (chime is not null) Audio.PlayChime(chime);

            var text = job.Status switch
            {
                AgentJobStatus.Completed => $"Done — {job.Title}. {Truncate(job.Summary, 160)}",
                AgentJobStatus.Failed => $"Job failed — {job.Title}. {Truncate(job.Summary, 120)}",
                AgentJobStatus.WaitingForApproval => $"I need your approval to continue {job.Title}.",
                _ => null
            };
            if (text is not null) _ = SpeakJobAnnouncementAsync(text);
        }
        catch { }
    }

    private async Task SpeakJobAnnouncementAsync(string text)
    {
        try
        {
            if (!OneBrain.VoiceOutputEnabled) return;
            await OneBrain.SpeakNaturallyAsync(text, ActiveProfile);
        }
        catch { }
    }

    private static string Truncate(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? string.Empty
        : s.Length <= max ? s.Trim()
        : s[..max].TrimEnd() + "…";

    private static void LogTraceLine(string msg)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Auther");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "auther-trace.log"),
                $"[{DateTimeOffset.Now:HH:mm:ss}] [trace] {msg}{Environment.NewLine}");
        }
        catch { }
    }

    private static void LogTurnLatency(string kind, params (string Name, double Ms)[] parts)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Auther");
            Directory.CreateDirectory(dir);
            var line = $"[{DateTimeOffset.Now:HH:mm:ss}] [latency] {kind}: " +
                string.Join(", ", parts.Select(p => $"{p.Name} {p.Ms:F0}ms")) + Environment.NewLine;
            File.AppendAllText(Path.Combine(dir, "auther-trace.log"), line);
        }
        catch { }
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
