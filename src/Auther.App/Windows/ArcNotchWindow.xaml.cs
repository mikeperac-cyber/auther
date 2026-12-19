using Auther.App.Shell;
using Auther.Contracts;
using Auther.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace Auther.App.Windows;

public sealed partial class ArcNotchWindow : Window
{
    private readonly App _app;
    private readonly DispatcherTimer _waveTimer;
    private Studio3DWindow? _studioWindow;
    private WorkShelfWindow? _workShelfWindow;
    private SettingsWindow? _settingsWindow;
    private TextBlock? _streamingBubbleText;
    private ApprovalRequest? _pendingInlineApproval;
    private CancellationTokenSource? _readCts;
    private CancellationTokenSource? _listenCts;
    private bool _isExpanded;
    private bool _isListeningVoice;
    private bool _waveformActive;
    private bool _isSpeaking;
    private bool _pointerOverCard;
    private DateTime? _hoveredSince;
    private bool _turnInProgress;
    private bool _userCollapsedDuringTurn;
    private double _waveTick;
    /// <summary>Phase currently shown; the status label is derived from it, never parsed back.</summary>
    private NotchActivityPhase _phase = NotchActivityPhase.Idle;
    private readonly DispatcherTimer _autoCollapseTimer;
    private readonly DispatcherTimer _idleHideTimer;
    private bool _idleTimedOut;

    private static readonly (SafetyMode Mode, string Label, Color Bg, Color Fg)[] SafetyModes =
    [
        (SafetyMode.VoiceAuto, "Voice Auto", Color.FromArgb(32, 59, 130, 246), Color.FromArgb(255, 147, 197, 253)),
        (SafetyMode.ConfirmEvery, "Confirm Every", Color.FromArgb(40, 245, 158, 11), Color.FromArgb(255, 252, 211, 77)),
        (SafetyMode.TutorOnly, "Tutor Only", Color.FromArgb(40, 31, 138, 76), Color.FromArgb(255, 134, 239, 172))
    ];

    public ArcNotchWindow(App app)
    {
        _app = app;
        InitializeComponent();
        ApplySafetyChip();
        // Settings (and this chip) change the mode through App.SetSafetyMode; mirror whatever it is now.
        _app.SafetyModeChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplySafetyChip);
        RefreshHeaderMeta();
        ConfigureIslandWindow();

        _waveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        _waveTimer.Tick += OnWaveTick;

        // HeyClicky-style ambient notch: the sheet self-collapses a few seconds after the
        // reply finishes speaking, instead of staying dropped open forever.
        _autoCollapseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _autoCollapseTimer.Tick += (_, _) => TryAutoCollapse();

        // Idle-hide: with no interaction for 30s the whole notch window disappears;
        // any agent activity, hotkey, or dictation brings it straight back.
        _idleHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _idleHideTimer.Tick += (_, _) => TryIdleHide();
        _idleHideTimer.Start();

        DropdownCard.PointerEntered += (_, _) => { _pointerOverCard = true; _hoveredSince = null; };
        DropdownCard.PointerExited += (_, _) => { _pointerOverCard = false; _hoveredSince = null; if (_isExpanded) ScheduleAutoCollapse(); };

        _app.OneBrain.PhaseChanged += (_, phase) => DispatcherQueue.TryEnqueue(() => UpdatePhase(phase));
        _app.Audio.SpeakingStateChanged += (_, speaking) => DispatcherQueue.TryEnqueue(() => OnSpeakingStateChanged(speaking));
        _app.OneBrain.ScreenReadCompleted += (_, snap) => DispatcherQueue.TryEnqueue(() =>
        {
            var title = string.IsNullOrWhiteSpace(snap.Foreground.ProcessName) ? "Desktop" : snap.Foreground.ProcessName;
            ScreenContextLabel.Text = $"Read: {title} ({snap.Lines.Count} lines)";
        });
        _app.OneBrain.AssistantTextDelta += (_, delta) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isExpanded && _turnInProgress && !_userCollapsedDuringTurn) SetExpanded(true);
            _streamingBubbleText ??= AddSpeechBubble(string.Empty, isUser: false);
            _streamingBubbleText.Text += delta;
            FeedScroll.ChangeView(null, FeedScroll.ScrollableHeight + 200, null);
        });
        _app.ToolExecutor.Scene3DRequested += (_, scene) => DispatcherQueue.TryEnqueue(() =>
        {
            AddActivityRow("\uF158", $"Opened 3D Studio · {scene.Title}", Color.FromArgb(255, 215, 229, 255), Color.FromArgb(255, 27, 58, 140));
            OpenStudio3D();
        });
        _app.ToolExecutor.BoardDrawn += (_, title) => DispatcherQueue.TryEnqueue(() =>
            AddActivityRow("\uE70F", $"Drew {title}", Color.FromArgb(255, 238, 227, 207), Color.FromArgb(255, 90, 61, 22)));
        _app.ToolExecutor.ApprovalRequested += (_, req) => DispatcherQueue.TryEnqueue(() =>
        {
            _pendingInlineApproval = req;
            InlineApprovalTitle.Text = $"Approve {req.ToolName}?";
            InlineApprovalDetail.Text = req.Summary;
            InlineApprovalCard.Visibility = Visibility.Visible;
            UpdatePhase(NotchActivityPhase.ApprovalWaiting);
            SetExpanded(true);
            AddActivityRow("\uE7BA", $"Needs approval: {req.ToolName}", Color.FromArgb(255, 254, 238, 199), Color.FromArgb(255, 90, 58, 0));
        });
        // Resolving an approval from another surface (Work Shelf) must also clear the inline notch card.
        _app.Jobs.ApprovalResolved += (_, approvalId) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_pendingInlineApproval?.Id != approvalId) return;
            _pendingInlineApproval = null;
            InlineApprovalCard.Visibility = Visibility.Collapsed;
            ResizeIslandWindow();
            if (_phase == NotchActivityPhase.ApprovalWaiting) UpdatePhase(NotchActivityPhase.Idle);
        });
        // A turn resumed after approval has no SubmitAskAsync continuation left to finalize its reply;
        // wire the completed text into the same Copy / Read aloud / Save actions.
        _app.OneBrain.TurnCompleted += (_, reply) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_turnInProgress || string.IsNullOrWhiteSpace(reply)) return;
            ShowReplyActions(reply);
            ScheduleAutoCollapse();
        });
        // Alt+Space = talk: starts/stops voice capture exactly like the mic button,
        // without stealing focus from the app you're working in.
        _app.Hotkeys.WakeTriggered += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            try { OnVoiceTalkClicked(this, new RoutedEventArgs()); } catch { }
        });
    }

    public void OpenAndFocusSheet()
    {
        _idleTimedOut = false;
        _idleHideTimer.Stop();
        try { AppWindow.Show(true); } catch { }
        SetExpanded(true);
        Win32WindowHelper.ActivateWindow(WindowNative.GetWindowHandle(this));
        PromptBox.Focus(FocusState.Programmatic);
    }

    public void RefreshActiveModelDisplay() => RefreshHeaderMeta();

    public void TriggerReadScreenAloud() => OnReadScreenClicked(this, new RoutedEventArgs());
    public void OpenWorkShelfWindow() => OnOpenWorkShelf(this, new RoutedEventArgs());

    /// <summary>Opens the 3D studio without a model turn; used by the --smoke-studio developer check.</summary>
    public bool OpenStudio3DForSmoke()
    {
        try { OpenStudio3D(); return _studioWindow is not null; }
        catch { return false; }
    }

    public bool HasStudioWindow => _studioWindow is not null;

    public void OpenSettingsWindow(string? section = null)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_app);
            _settingsWindow.Closed += (_, _) =>
            {
                _settingsWindow = null;
                RefreshHeaderMeta();
            };
        }
        if (!string.IsNullOrWhiteSpace(section))
            _settingsWindow.OpenSection(section);
        _settingsWindow.Activate();
    }

    private void ConfigureIslandWindow()
    {
        TransparentBackdrop.MakeBorderlessTransparent(this, clickThrough: false);
        ApplyCaptureAffinity();
        ResizeIslandWindow();
    }

    public void ApplyCaptureAffinity()
    {
        try
        {
            Win32WindowHelper.SetExcludeFromCapture(WindowNative.GetWindowHandle(this), _app.Preferences.ExcludeFromCapture);
        }
        catch { }
    }

    private void RefreshHeaderMeta()
    {
        ModelLabel.Text = $"{_app.ActiveProfile.Name} · {_app.ActiveProfile.ModelId}";
        var cfg = _app.OneBrain.AudioConfig;
        var activeId = cfg.TtsBackend switch
        {
            TtsBackend.KokoroLocalNeural => cfg.KokoroVoiceId,
            TtsBackend.EdgeNeural => cfg.EdgeVoiceId,
            TtsBackend.ElevenLabs => cfg.ElevenLabsVoiceId,
            TtsBackend.OpenAiCompatible => cfg.TtsVoice,
            _ => cfg.LocalVoiceName
        };
        var voiceName = VoiceCatalog.Find(cfg.TtsBackend, activeId)?.DisplayName
            ?? (string.IsNullOrWhiteSpace(activeId) ? "System" : activeId);
        var engineTag = cfg.TtsBackend switch
        {
            TtsBackend.KokoroLocalNeural => "Neural",
            TtsBackend.EdgeNeural => "Edge",
            TtsBackend.ElevenLabs => "11Labs",
            TtsBackend.OpenAiCompatible => "API",
            _ => "Win"
        };
        ActiveVoiceChipText.Text = $"{voiceName} · {engineTag}";

        try
        {
            var fg = _app.Uia.GetForegroundSignature();
            if (!string.IsNullOrWhiteSpace(fg.ProcessName) &&
                !fg.ProcessName.Equals("Auther.App", StringComparison.OrdinalIgnoreCase))
            {
                ScreenContextLabel.Text = $"Seeing: {fg.ProcessName}";
            }
        }
        catch { }
    }

    private void ResizeIslandWindow()
    {
        var display = _app.Capture.GetPrimaryDisplay();
        var scale = display.ScaleFactor;
        var dipW = _isExpanded ? 560 : 376;
        var dipH = _isExpanded ? (_pendingInlineApproval is not null ? 492 : 426) : 54;
        var pxW = TransparentBackdrop.DipToPx(dipW, scale);
        var pxH = TransparentBackdrop.DipToPx(dipH, scale);
        var x = display.OriginX + Math.Max(0, (display.WidthPx - pxW) / 2);
        var y = display.OriginY + 8;
        AppWindow.MoveAndResize(new RectInt32(x, y, pxW, pxH));
    }

    private void SetExpanded(bool expanded)
    {
        _isExpanded = expanded;
        DropdownCard.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ChevronIcon.Glyph = expanded ? "\uE70E" : "\uE70D";
        RefreshHeaderMeta();
        ResizeIslandWindow();
        if (expanded)
        {
            Win32WindowHelper.ActivateWindow(WindowNative.GetWindowHandle(this));
            PromptBox.Focus(FocusState.Programmatic);
            _ = RefreshIdeasAsync();
        }
        UpdateAmbientVisibility();
        if (expanded) ScheduleAutoCollapse();
        else { _pointerOverCard = false; _hoveredSince = null; }
    }

    private void OnWaveTick(object? sender, object e)
    {
        if (!_waveformActive) return;
        _waveTick += 0.45;
        WaveBar1.Height = 5 + 9 * Math.Abs(Math.Sin(_waveTick));
        WaveBar2.Height = 6 + 11 * Math.Abs(Math.Sin(_waveTick + 0.8));
        WaveBar3.Height = 7 + 12 * Math.Abs(Math.Sin(_waveTick + 1.6));
        WaveBar4.Height = 6 + 11 * Math.Abs(Math.Sin(_waveTick + 2.4));
        WaveBar5.Height = 5 + 9 * Math.Abs(Math.Sin(_waveTick + 3.2));
    }

    private TextBlock AddSpeechBubble(string text, bool isUser)
    {
        var tb = new TextBlock
        {
            Text = text,
            Foreground = new SolidColorBrush(isUser ? Color.FromArgb(255, 14, 23, 42) : Color.FromArgb(255, 242, 242, 247)),
            FontFamily = new FontFamily("Segoe UI Variable Text"),
            FontSize = 12.5,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap
        };
        var bubble = new Border
        {
            Background = isUser
                ? (Brush)Application.Current.Resources["IceGelGradientBrush"]
                : new SolidColorBrush(Color.FromArgb(255, 39, 39, 46)),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(13, 8, 13, 8),
            HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = 450,
            Child = tb
        };
        BubblesStack.Children.Add(bubble);
        TrimFeed();
        FeedScroll.ChangeView(null, FeedScroll.ScrollableHeight + 200, null);
        return tb;
    }

    private void AddActivityRow(string glyph, string label, Color tileBg, Color tileFg)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(2, 2, 0, 2) };
        row.Children.Add(new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(tileBg),
            Child = new FontIcon { Glyph = glyph, FontSize = 11, Foreground = new SolidColorBrush(tileFg) }
        });
        row.Children.Add(new TextBlock
        {
            Text = $"{label}  ·  {DateTime.Now:t}",
            Foreground = new SolidColorBrush(Color.FromArgb(255, 165, 165, 175)),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        });
        BubblesStack.Children.Add(row);
        TrimFeed();
        FeedScroll.ChangeView(null, FeedScroll.ScrollableHeight + 200, null);
    }

    private void TrimFeed()
    {
        while (BubblesStack.Children.Count > 14)
            BubblesStack.Children.RemoveAt(0);
    }

    private void OnSheetDotGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        DotGridHelper.Render(SheetDotGrid, e.NewSize.Width, e.NewSize.Height, spacing: 20.0);

    private void ScheduleAutoCollapse()
    {
        if (!_isExpanded) return;
        _autoCollapseTimer.Stop();
        _autoCollapseTimer.Start();
    }

    private void TryAutoCollapse()
    {
        _autoCollapseTimer.Stop();
        if (!_isExpanded) return;
        if (_isSpeaking || _turnInProgress || _isListeningVoice) return;
        if (_pendingInlineApproval is not null) return;
        if (_phase is not (NotchActivityPhase.Idle or NotchActivityPhase.Speaking)) return;
        if (PromptBox.FocusState != FocusState.Unfocused || !string.IsNullOrWhiteSpace(PromptBox.Text))
        {
            // Never collapse the sheet while the user is composing a request; check again later.
            ScheduleAutoCollapse();
            return;
        }
        if (_pointerOverCard)
        {
            // Hovering only postpones collapse briefly — a parked cursor must not pin the sheet open.
            _hoveredSince ??= DateTime.UtcNow;
            if (DateTime.UtcNow - _hoveredSince.Value < TimeSpan.FromSeconds(20))
            {
                ScheduleAutoCollapse();
                return;
            }
        }
        _hoveredSince = null;
        SetExpanded(false);
        _userCollapsedDuringTurn = false;
        _idleHideTimer.Stop();
        _idleHideTimer.Start();
    }

    /// <summary>Hides the whole notch window after prolonged inactivity; any phase change or hotkey restores it.</summary>
    private void TryIdleHide()
    {
        _idleHideTimer.Stop();
        if (_isExpanded || _isSpeaking || _turnInProgress || _isListeningVoice) return;
        if (_pointerOverCard || _pendingInlineApproval is not null) return;
        if (_phase != NotchActivityPhase.Idle) return;
        _idleTimedOut = true;
        UpdateAmbientVisibility();
    }

    private void UpdatePhase(NotchActivityPhase phase)
    {
        _phase = phase;
        if (phase == NotchActivityPhase.Idle)
        {
            ScheduleAutoCollapse();
            _idleTimedOut = false;
            _idleHideTimer.Stop();
            _idleHideTimer.Start();
        }
        else
        {
            _autoCollapseTimer.Stop();
            _idleTimedOut = false;
            _idleHideTimer.Stop();
        }

        StatusText.Text = phase switch
        {
            NotchActivityPhase.Idle => "Auther",
            NotchActivityPhase.Thinking => "Thinking",
            NotchActivityPhase.Speaking => "Speaking",
            NotchActivityPhase.Listening => "Listening",
            NotchActivityPhase.Dictating => "Dictating",
            NotchActivityPhase.Drawing => "Drawing",
            NotchActivityPhase.AgentWorking => "Agent",
            NotchActivityPhase.ApprovalWaiting => "Approve",
            _ => "Auther"
        };

        var showWave = phase is NotchActivityPhase.Speaking or NotchActivityPhase.Listening or NotchActivityPhase.Dictating;
        _waveformActive = showWave;
        WaveformPanel.Visibility = showWave ? Visibility.Visible : Visibility.Collapsed;
        if (showWave && !_waveTimer.IsEnabled) _waveTimer.Start();
        else if (!showWave && _waveTimer.IsEnabled) _waveTimer.Stop();

        PhaseDot.Visibility = (!showWave && phase != NotchActivityPhase.Idle) ? Visibility.Visible : Visibility.Collapsed;
        PhaseDot.Fill = new SolidColorBrush(phase switch
        {
            NotchActivityPhase.Listening => Color.FromArgb(255, 255, 59, 48),
            NotchActivityPhase.Speaking => Color.FromArgb(255, 56, 189, 248),
            NotchActivityPhase.Dictating => Color.FromArgb(255, 52, 211, 153),
            NotchActivityPhase.Thinking or NotchActivityPhase.AgentWorking => Color.FromArgb(255, 144, 184, 255),
            NotchActivityPhase.Drawing or NotchActivityPhase.Guiding => Color.FromArgb(255, 255, 59, 48),
            NotchActivityPhase.ApprovalWaiting => Color.FromArgb(255, 251, 191, 36),
            _ => Color.FromArgb(255, 56, 189, 248)
        });

        UpdateAmbientVisibility();
    }

    private bool _ambientHidden;
    private bool _windowHidden;

    /// <summary>HeyClicky-style fullscreen guard: hide the idle pill while another app owns the screen; voice keeps working.</summary>
    public void SetAmbientHidden(bool hidden)
    {
        _ambientHidden = hidden;
        UpdateAmbientVisibility();
    }

    private void UpdateAmbientVisibility()
    {
        var hide = (_ambientHidden || _idleTimedOut) && !_isExpanded && _phase == NotchActivityPhase.Idle;
        if (hide == _windowHidden) return;
        _windowHidden = hide;
        try { if (hide) AppWindow.Hide(); else AppWindow.Show(false); } catch { }
    }

    /// <summary>Text-composer hotkey (Ctrl double-tap): expand the island and focus the prompt box.</summary>
    public void FocusTextComposer()
    {
        if (!_isExpanded) SetExpanded(true);
        PromptBox.Focus(FocusState.Programmatic);
    }

    /// <summary>Handles of auxiliary top-level windows (3D studio, work shelf, settings) for CaptureYield.</summary>
    public IReadOnlyList<nint> GetAuxWindowHandles()
    {
        var list = new List<nint>();
        foreach (var w in new Window?[] { _studioWindow, _workShelfWindow, _settingsWindow })
        {
            if (w is not null)
            {
                try { list.Add(WindowNative.GetWindowHandle(w)); } catch { }
            }
        }
        return list;
    }

    public void CancelActiveReading()
    {
        try { _readCts?.Cancel(); } catch { }
        try { _listenCts?.Cancel(); } catch { }
    }

    private async void OnReadScreenClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            _readCts?.Cancel();
            _readCts?.Dispose();
            _readCts = new CancellationTokenSource();
            var ct = _readCts.Token;

            if (!_isExpanded) SetExpanded(true);
            AddActivityRow("\uE736", "Reading desktop screen aloud with live spotlight", Color.FromArgb(255, 254, 238, 199), Color.FromArgb(255, 90, 58, 0));
            _streamingBubbleText = null;
            await _app.OneBrain.ReadScreenAloudAsync(_app.ActiveProfile, saveToNotepad: false, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AddSpeechBubble($"Screen reading hit an issue: {ex.Message}", isUser: false); }
        finally { _streamingBubbleText = null; }
    }

    private async void OnQuickChipClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button btn && btn.Tag is string prompt)
            {
                PromptBox.Text = prompt;
                await SubmitAskAsync();
            }
        }
        catch { }
    }

    private async void OnInlineApproveClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_pendingInlineApproval is null) return;
            var id = _pendingInlineApproval.Id;
            var tool = _pendingInlineApproval.ToolName;
            _pendingInlineApproval = null;
            InlineApprovalCard.Visibility = Visibility.Collapsed;
            ResizeIslandWindow();
            AddActivityRow("\uE73E", $"Approved {tool}", Color.FromArgb(255, 211, 240, 220), Color.FromArgb(255, 29, 90, 51));
            await _app.Jobs.ResolveApprovalAsync(new ApprovalDecision(id, ApprovalDecisionKind.Approve), _app.OneBrain.SafetyMode);
            UpdatePhase(NotchActivityPhase.Idle);
        }
        catch { UpdatePhase(NotchActivityPhase.Idle); }
    }

    private async void OnInlineCancelClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_pendingInlineApproval is null) return;
            var id = _pendingInlineApproval.Id;
            var tool = _pendingInlineApproval.ToolName;
            _pendingInlineApproval = null;
            InlineApprovalCard.Visibility = Visibility.Collapsed;
            ResizeIslandWindow();
            AddActivityRow("\uE711", $"Cancelled {tool}", Color.FromArgb(255, 251, 214, 227), Color.FromArgb(255, 122, 31, 53));
            await _app.Jobs.ResolveApprovalAsync(new ApprovalDecision(id, ApprovalDecisionKind.Cancel), _app.OneBrain.SafetyMode);
            UpdatePhase(NotchActivityPhase.Idle);
        }
        catch { UpdatePhase(NotchActivityPhase.Idle); }
    }

    private void OnToggleVoiceOutputClicked(object sender, RoutedEventArgs e)
    {
        _app.Audio.StopSpeaking();
        _app.OneBrain.VoiceOutputEnabled = !_app.OneBrain.VoiceOutputEnabled;
        var on = _app.OneBrain.VoiceOutputEnabled;
        SpeakerGlyph.Glyph = on ? "\uE767" : "\uE74F";
        SpeakerIconBtn.Background = new SolidColorBrush(on ? Color.FromArgb(30, 59, 130, 246) : Color.FromArgb(0, 0, 0, 0));
        SpeakerIconBtn.Foreground = new SolidColorBrush(on ? Color.FromArgb(255, 147, 197, 253) : Color.FromArgb(255, 138, 138, 148));
    }

    private void OnToggleExpandClicked(object sender, RoutedEventArgs e)
    {
        var collapsing = _isExpanded;
        SetExpanded(!_isExpanded);
        if (collapsing && _turnInProgress) _userCollapsedDuringTurn = true;
    }

    private async void OnVoiceTalkClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            // Second click while listening immediately ends recording & transcribes right away
            if (_isListeningVoice)
            {
                try { _listenCts?.Cancel(); } catch { }
                return;
            }

            _isListeningVoice = true;
            _listenCts?.Dispose();
            _listenCts = new CancellationTokenSource();
            var ct = _listenCts.Token;

            _app.Audio.StopSpeaking();
            UpdatePhase(NotchActivityPhase.Listening);
            MicIconBtn.Background = new SolidColorBrush(Color.FromArgb(255, 225, 29, 72));
            MicIconBtn.Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
            TalkGelLabel.Text = "Listening… (auto-sends on pause)";
            _app.Audio.PlayChime("wake");

            byte[] wav;
            try
            {
                wav = await _app.Audio.CaptureSpeechWavAsync(_app.OneBrain.AudioConfig, ct);
            }
            catch (OperationCanceledException)
            {
                wav = _app.Audio.StopRecordingWav();
            }

            _isListeningVoice = false;
            MicIconBtn.Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
            MicIconBtn.Foreground = new SolidColorBrush(Color.FromArgb(255, 212, 212, 220));
            TalkGelLabel.Text = "Transcribing…";
            UpdatePhase(NotchActivityPhase.Thinking);

            var transcript = wav.Length > 512
                ? await _app.Dictation.TranscribeWavAsync(wav, _app.OneBrain.AudioConfig)
                : string.Empty;

            TalkGelLabel.Text = "Alt + Space to talk";

            if (string.IsNullOrWhiteSpace(transcript))
            {
                UpdatePhase(NotchActivityPhase.Idle);
                SetExpanded(true);
                AddSpeechBubble("I didn't catch any clear speech — check your selected Microphone in Settings or try speaking closer to the mic.", isUser: false);
                return;
            }

            PromptBox.Text = transcript;
            await SubmitAskAsync();
        }
        catch (Exception ex)
        {
            _isListeningVoice = false;
            MicIconBtn.Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
            MicIconBtn.Foreground = new SolidColorBrush(Color.FromArgb(255, 212, 212, 220));
            TalkGelLabel.Text = "Alt + Space to talk";
            UpdatePhase(NotchActivityPhase.Idle);
            AddSpeechBubble($"Voice input issue: {ex.Message}", isUser: false);
        }
    }

    private void OnCycleSafetyMode(object sender, RoutedEventArgs e)
    {
        // Step from the mode actually in force (Settings may have changed it), not from a private counter.
        var current = Array.FindIndex(SafetyModes, m => m.Mode == _app.OneBrain.SafetyMode);
        _app.SetSafetyMode(SafetyModes[(current + 1) % SafetyModes.Length].Mode);
    }

    /// <summary>Shows the safety mode in force; called on every change from Settings or the chip itself.</summary>
    private void ApplySafetyChip()
    {
        var entry = SafetyModes[0];
        foreach (var candidate in SafetyModes)
        {
            if (candidate.Mode == _app.OneBrain.SafetyMode) { entry = candidate; break; }
        }
        SafetyChipButton.Content = entry.Label;
        SafetyChipButton.Background = new SolidColorBrush(entry.Bg);
        SafetyChipButton.Foreground = new SolidColorBrush(entry.Fg);
    }

    /// <summary>Utterances show Speaking while they play, then hand back to whatever is still running instead of forcing Idle.</summary>
    private void OnSpeakingStateChanged(bool speaking)
    {
        _isSpeaking = speaking;
        if (speaking)
        {
            // A chime under the user's own microphone must not replace Listening/Dictating with Speaking.
            if (_phase is not (NotchActivityPhase.Listening or NotchActivityPhase.Dictating))
                UpdatePhase(NotchActivityPhase.Speaking);
            return;
        }
        if (_phase == NotchActivityPhase.Speaking) UpdatePhase(PhaseAfterSpeaking());
    }

    /// <summary>Phase to return to once an utterance ends: an active turn, approval, guide or job keeps its own.</summary>
    private NotchActivityPhase PhaseAfterSpeaking()
    {
        if (_turnInProgress || _app.OneBrain.IsTurnActive) return NotchActivityPhase.Thinking;
        if (_pendingInlineApproval is not null) return NotchActivityPhase.ApprovalWaiting;
        if (_app.OneBrain.ActiveGuideStep is not null) return NotchActivityPhase.Guiding;
        if (_app.Jobs.ListJobs().Any(j => j.Status is AgentJobStatus.Running or AgentJobStatus.Queued or AgentJobStatus.WaitingForApproval))
            return NotchActivityPhase.AgentWorking;
        return NotchActivityPhase.Idle;
    }

    private async void OnPromptKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            try { await SubmitAskAsync(); } catch { }
        }
    }

    private string? _lastReplyText;

    /// <summary>Shows tappable follow-up suggestion chips (HeyClicky next-step pills).</summary>
    public void ShowFollowupChips(IReadOnlyList<string> steps)
    {
        FollowupChipsPanel.Items.Clear();
        foreach (var step in steps.Take(4))
        {
            var btn = new Button
            {
                Content = $"✦ {step}",
                Tag = step,
                Style = (Style)Application.Current.Resources["GelPillButtonStyle"],
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 6, 4),
                FontSize = 10.5
            };
            btn.Click += OnFollowupChipClicked;
            FollowupChipsPanel.Items.Add(btn);
        }
        FollowupChipsPanel.Visibility = FollowupChipsPanel.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnFollowupChipClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: string prompt } && !string.IsNullOrWhiteSpace(prompt))
            {
                FollowupChipsPanel.Visibility = Visibility.Collapsed;
                await SubmitPromptAsync(prompt);
            }
        }
        catch { }
    }

    /// <summary>Asks <paramref name="prompt"/> through the panel's normal ask path (bubbles, phases, speech).</summary>
    public Task SubmitPromptAsync(string prompt)
    {
        PromptBox.Text = prompt;
        return SubmitAskAsync();
    }

    /// <summary>Replaces the streamed reply bubble with one short bubble per step (answer first).</summary>
    private void ShowReplyAsSteps(string reply)
    {
        var chunks = Auther.Core.OneBrain.ReplyChunker.Split(reply);
        if (chunks.Count < 2)
        {
            if (_streamingBubbleText is null) AddSpeechBubble(reply, isUser: false);
            return;
        }
        if (_streamingBubbleText?.Parent is Border streamed) BubblesStack.Children.Remove(streamed);
        _streamingBubbleText = null;
        foreach (var chunk in chunks) AddSpeechBubble(chunk, isUser: false);
    }

    private Border? _ideasCard;
    private bool _ideasLoading;

    /// <summary>Fetches today's ideas (cached per day; generated only here, when the panel opens) and shows them.</summary>
    private async Task RefreshIdeasAsync()
    {
        if (_ideasLoading) return;
        _ideasLoading = true;
        try
        {
            var enabled = _app.Preferences?.SuggestTasks == true;
            var ideas = await Task.Run(() => _app.Suggestions.GetTodayAsync(_app.ActiveProfile, enabled));
            RenderIdeas(ideas);
        }
        catch { }
        finally { _ideasLoading = false; }
    }

    private void RenderIdeas(IReadOnlyList<TaskSuggestion> ideas)
    {
        if (_ideasCard is not null) BubblesStack.Children.Remove(_ideasCard);
        _ideasCard = null;
        if (ideas.Count == 0) return;

        var list = new StackPanel { Spacing = 6 };
        list.Children.Add(new TextBlock
        {
            Text = ideas.Count == 1 ? "1 idea for today" : $"{ideas.Count} ideas for today",
            Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 245, 247)),
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        foreach (var idea in ideas)
        {
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock
            {
                Text = idea.Daily ? $"↻ {idea.Title}" : idea.Title,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 226, 226, 234)),
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(title, $"Why: {idea.Why}\n\nPlan: {idea.Plan}");
            row.Children.Add(title);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            Button Pill(string text, RoutedEventHandler click, bool primary = false)
            {
                var b = new Button
                {
                    Content = text,
                    Style = (Style)Application.Current.Resources[primary ? "IceGelPillButtonStyle" : "GelPillButtonStyle"],
                    Padding = new Thickness(9, 3, 9, 3),
                    FontSize = 10.5
                };
                b.Click += click;
                return b;
            }
            buttons.Children.Add(Pill("Do it", (_, _) => StartIdea(idea, row), primary: true));
            buttons.Children.Add(Pill("Adjust", (_, _) => { PromptBox.Text = idea.Plan; PromptBox.Focus(FocusState.Programmatic); }));
            buttons.Children.Add(Pill("Nah", (_, _) => { _app.Suggestions.Dismiss(idea.Id); list.Children.Remove(row); }));
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);
            list.Children.Add(row);
        }
        _ideasCard = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 35, 35, 42)),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(13, 10, 13, 10),
            Child = list
        };
        BubblesStack.Children.Insert(Math.Min(1, BubblesStack.Children.Count), _ideasCard);
    }

    /// <summary>Do it: starts a background job under the current safety mode (and a daily routine when it repeats).</summary>
    private void StartIdea(TaskSuggestion idea, FrameworkElement row)
    {
        _app.Suggestions.Dismiss(idea.Id);
        if (row.Parent is Panel p) p.Children.Remove(row);
        if (idea.Daily) _app.Routines.CreateRoutine(idea.Title, idea.Plan, "daily");
        _app.Database.SaveAgentTemplate(new AgentTemplate(idea.Id, idea.Title, idea.Why, idea.Plan));
        _ = _app.Jobs.StartJobAsync(_app.ActiveProfile, idea.Title, idea.Plan, _app.OneBrain.SafetyMode);
        AddActivityRow("\uE768", $"Started {idea.Title}", Color.FromArgb(255, 211, 240, 220), Color.FromArgb(255, 29, 90, 51));
    }

    private void ShowReplyActions(string? replyText)
    {
        _lastReplyText = replyText;
        ReplyActionsPanel.Visibility = string.IsNullOrWhiteSpace(replyText) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnCopyReplyClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_lastReplyText)) return;
            var dp = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(_lastReplyText);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            AddActivityRow("⧉", "Copied reply to clipboard", Color.FromArgb(255, 254, 238, 199), Color.FromArgb(255, 90, 58, 0));
        }
        catch { }
    }

    private async void OnReadReplyAloudClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_lastReplyText)) return;
            await _app.OneBrain.SpeakNaturallyAsync(_lastReplyText, _app.ActiveProfile);
        }
        catch { }
    }

    private void OnSaveReplyToNoteClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_lastReplyText)) return;
            _app.OpenAndWriteInkNotepad(_app.InkNotepad is null ? "Auther Note" : string.Empty, $"**Auther**\n\n{_lastReplyText}", append: true);
            AddActivityRow("✎", "Saved reply to Ink Note", Color.FromArgb(255, 254, 238, 199), Color.FromArgb(255, 90, 58, 0));
        }
        catch { }
    }

    private async Task SubmitAskAsync()
    {
        var prompt = PromptBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(prompt)) return;
        _app.CloseFollowupChips();

        PromptBox.Text = string.Empty;
        FollowupChipsPanel.Visibility = Visibility.Collapsed;
        ReplyActionsPanel.Visibility = Visibility.Collapsed;
        _turnInProgress = true;
        _userCollapsedDuringTurn = false;
        if (!_isExpanded) SetExpanded(true);
        AddSpeechBubble(prompt, isUser: true);
        _streamingBubbleText = null;
        AskButton.IsEnabled = false;
        try
        {
            var reply = await _app.OneBrain.AskAsync(_app.ActiveProfile, prompt, includeScreenContext: true, speakReply: _app.OneBrain.VoiceOutputEnabled);
            var full = !string.IsNullOrWhiteSpace(reply) ? reply : _streamingBubbleText?.Text;
            if (!string.IsNullOrWhiteSpace(full)) ShowReplyAsSteps(full);
            ShowReplyActions(full);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AddSpeechBubble($"Something went wrong: {ex.Message}", isUser: false);
        }
        finally
        {
            _turnInProgress = false;
            _streamingBubbleText = null;
            AskButton.IsEnabled = true;
            ScheduleAutoCollapse();
        }
    }

    private async void OnSpawnJobClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var goal = PromptBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(goal))
            {
                OnOpenWorkShelf(sender, e);
                return;
            }

            PromptBox.Text = string.Empty;
            AddActivityRow("\uE99A", $"Started job: {goal}", Color.FromArgb(255, 211, 240, 220), Color.FromArgb(255, 29, 90, 51));
            UpdatePhase(NotchActivityPhase.AgentWorking);
            _ = _app.OneBrain.SpeakNaturallyAsync($"Starting background job: {goal}", _app.ActiveProfile);
            var finished = await _app.Jobs.StartJobAsync(_app.ActiveProfile, goal.Length > 42 ? goal[..42] + "…" : goal, goal, _app.OneBrain.SafetyMode);
            UpdatePhase(NotchActivityPhase.Idle);
            if (finished.Status == AgentJobStatus.WaitingForApproval)
                _ = _app.OneBrain.SpeakNaturallyAsync("I paused your background job because I need your approval.", _app.ActiveProfile);
            else if (finished.Status == AgentJobStatus.Completed)
                _ = _app.OneBrain.SpeakNaturallyAsync($"Done! {finished.Summary}", _app.ActiveProfile);
        }
        catch (Exception ex)
        {
            UpdatePhase(NotchActivityPhase.Idle);
            AddSpeechBubble($"Background job error: {ex.Message}", isUser: false);
        }
    }

    private void OpenStudio3D()
    {
        if (_studioWindow is null)
        {
            _studioWindow = new Studio3DWindow(_app);
            _studioWindow.Closed += (_, _) => _studioWindow = null;
        }
        _studioWindow.RefreshScene();
        _studioWindow.Activate();
    }

    private void OnOpenWorkShelf(object sender, RoutedEventArgs e)
    {
        if (_workShelfWindow is null)
        {
            _workShelfWindow = new WorkShelfWindow(_app);
            _workShelfWindow.Closed += (_, _) => _workShelfWindow = null;
        }
        _workShelfWindow.RefreshShelf();
        _workShelfWindow.Activate();
    }

    private void OnPopNotepadClicked(object sender, RoutedEventArgs e)
    {
        // Welcome text only for a fresh note; an open note keeps the user's text.
        var isNew = _app.InkNotepad is null;
        _app.OpenAndWriteInkNotepad(
            isNew ? "Auther Ink Note" : string.Empty,
            isNew
                ? "Welcome to Auther's Floating Ink Notepad.\n\n• Click Scan Screen below to OCR-read your desktop straight into this note.\n• Click ▶ Read to hear your notes in Kokoro-82M Studio Neural voice.\n• Switch between 7 pastel paper stocks at the top right or export to Markdown."
                : string.Empty,
            append: false);
        AddActivityRow("\uE70B", "Popped out Floating Ink Notepad", Color.FromArgb(255, 254, 238, 199), Color.FromArgb(255, 90, 58, 0));
        _ = _app.OneBrain.SpeakNaturallyAsync("Opened your floating Ink Notepad.", _app.ActiveProfile);
    }

    private void OnOpenVoiceStudio(object sender, RoutedEventArgs e) => OpenSettingsWindow("voice");
    private void OnOpenSettings(object sender, RoutedEventArgs e) => OpenSettingsWindow();
}
