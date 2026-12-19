using Auther.App.Shell;
using Auther.Contracts;
using Auther.Core.OneBrain;
using Auther.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Auther.App.Windows;

/// <summary>
/// Hand-crafted floating Ink & Paper notepad that pops out on command, supports 7 tactile paper stocks,
/// and animates live character-by-character writing coordinated with Auther's Companion Cursor.
/// </summary>
public sealed partial class InkNotepadWindow : Window
{
    private readonly App _app;
    private bool _pinnedTop = true;
    private bool _isClosed;

    private static readonly Dictionary<string, (Color Paper, Color Wash, Color Divider, Color TagBg, Color TagFg)> Stocks = new()
    {
        ["parchment"] = (Hex("#FBF7EC"), Hex("#F4EEE2"), Hex("#E4D9C5"), Hex("#EEE3CF"), Hex("#5A3D16")),
        ["sky"]       = (Hex("#EBF1FD"), Hex("#DFEAFC"), Hex("#C7DAFA"), Hex("#D7E5FF"), Hex("#1B3A8C")),
        ["butter"]    = (Hex("#FCF5E3"), Hex("#F8ECCE"), Hex("#E8D8AE"), Hex("#FEEEC7"), Hex("#5A3A00")),
        ["sage"]      = (Hex("#E9F6EC"), Hex("#DCF0E1"), Hex("#C0E2C8"), Hex("#D3F0DC"), Hex("#1D5A33")),
        ["lavender"]  = (Hex("#F0EEFD"), Hex("#E5E1FC"), Hex("#CEC7F7"), Hex("#E3DEFF"), Hex("#2B3990")),
        ["peach"]     = (Hex("#FDEEE5"), Hex("#FBE2D3"), Hex("#F0CAB5"), Hex("#FFDDC9"), Hex("#8A3B0F")),
        ["rose"]      = (Hex("#FCE9F1"), Hex("#F9DAE7"), Hex("#EBBFD2"), Hex("#FFC7E1"), Hex("#7A1F35"))
    };

    public InkNotepadWindow(App app)
    {
        _app = app;
        InitializeComponent();

        TransparentBackdrop.MakeBorderlessCardWindow(this, TitleBarRegion, darkBorder: false);
        var display = _app.Capture.GetPrimaryDisplay();
        var w = TransparentBackdrop.DipToPx(480, display.ScaleFactor);
        var h = TransparentBackdrop.DipToPx(540, display.ScaleFactor);
        var x = display.OriginX + Math.Max(24, display.WidthPx - w - 42);
        var y = display.OriginY + 86;
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));

        if (AppWindow.Presenter is OverlappedPresenter p)
            p.IsAlwaysOnTop = true;

        Closed += (_, _) =>
        {
            _isClosed = true;
            _revealTimer?.Stop();
        };
        ApplyHandwritingFont();
        // TextBox marks pointer presses handled, so listen for handled ones too.
        EditorBox.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(OnEditorPointerPressed), true);
    }

    private static readonly FontFamily HandFont = new("Ink Free");
    private static readonly FontFamily PlainFont = new("Segoe UI Variable Text");
    private bool Handwriting => _app.Preferences?.NoteHandwriting != false;
    private void ApplyHandwritingFont() => EditorBox.FontFamily = Handwriting ? HandFont : PlainFont;

    private void OnHandwritingClicked(object sender, RoutedEventArgs e)
    {
        if (_app.Preferences is { } prefs) _app.SavePreferences(prefs with { NoteHandwriting = !Handwriting });
        ApplyHandwritingFont();
    }

    // Write-out animation state: the full text being revealed, its already-visible prefix and the frame plan.
    private DispatcherQueueTimer? _revealTimer;
    private string? _revealFull;
    private string _revealBase = string.Empty;
    private IReadOnlyList<int> _revealSteps = [];
    private int _revealFrame;

    private void StartReveal(string baseText, string fullText)
    {
        _revealBase = baseText;
        _revealFull = fullText;
        _revealSteps = NoteRevealPlan.Steps(fullText.Length - baseText.Length);
        _revealFrame = 0;
        EditorBox.Text = baseText;
        if (_revealTimer is null)
        {
            _revealTimer = DispatcherQueue.CreateTimer();
            _revealTimer.Interval = TimeSpan.FromMilliseconds(30);
            _revealTimer.Tick += (_, _) => RevealNextFrame();
        }
        _revealTimer.Start();
    }

    private void RevealNextFrame()
    {
        if (_revealFull is null || _revealFrame >= _revealSteps.Count) { FinishReveal(); return; }
        EditorBox.Text = _revealFull[..(_revealBase.Length + _revealSteps[_revealFrame++])];
        EditorBox.SelectionStart = (EditorBox.Text ?? string.Empty).Length;
        if (_revealFrame >= _revealSteps.Count) FinishReveal();
    }

    /// <summary>Shows the whole note at once (end of the animation, or the user started typing or clicking).</summary>
    private void FinishReveal()
    {
        _revealTimer?.Stop();
        if (_revealFull is not { } full) return;
        _revealFull = null;
        if (EditorBox.Text != full) EditorBox.Text = full;
        EditorBox.SelectionStart = full.Length;
        UpdateWordCount();
    }

    private void OnEditorKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e) => FinishReveal();
    private void OnEditorPointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => FinishReveal();

    public NormalizedPoint GetWindowCenterNormalized()
    {
        var display = _app.Capture.GetPrimaryDisplay();
        var pos = AppWindow.Position;
        var sz = AppWindow.Size;
        return CoordinateMath.PixelToNorm(pos.X + sz.Width / 2, pos.Y + sz.Height / 3, display);
    }

    public void ApplyNote(string title, string markdown, bool append)
    {
        if (_isClosed) throw new ObjectDisposedException(nameof(InkNotepadWindow));

        if (!string.IsNullOrWhiteSpace(title)) NoteTitleText.Text = title;
        FinishReveal();
        var current = EditorBox.Text ?? string.Empty;
        var full = !append ? markdown ?? string.Empty
            : string.IsNullOrEmpty(markdown) ? current
            : string.IsNullOrEmpty(current) ? markdown : $"{current}\n\n{markdown}";
        var keep = append ? current : string.Empty;

        if (Handwriting && full.Length > keep.Length && full.StartsWith(keep, StringComparison.Ordinal))
            StartReveal(keep, full);
        else
            EditorBox.Text = full;

        EditorBox.SelectionStart = (EditorBox.Text ?? string.Empty).Length;
        EditorBox.SelectionLength = 0;
        // TextChanged doesn't fire for text set before the window loads, so refresh the count here
        // (from the full note, even while it is still being written out).
        UpdateWordCount(full);
        TagText.Text = "INK NOTE";
        StatusLineText.Text = $"Updated {DateTime.Now:t} · Click any swatch to change paper";
    }

    public void PlayNoteEffects(string markdown)
    {
        if (string.IsNullOrEmpty(markdown) || _isClosed) return;
        try
        {
            _app.CompanionCursor?.FlyToNormalizedTarget(GetWindowCenterNormalized(), "Writing note…",
                Math.Clamp(markdown.Length * 22 + 900, 1500, 7000));
        }
        catch { }
        try { _app.Foley.PlayStrokeFoley(340); }
        catch { }
    }

    private void OnPaperColorClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string key && Stocks.TryGetValue(key, out var s))
        {
            PaperRoot.Background = new SolidColorBrush(s.Paper);
            TitleBarRegion.Background = new SolidColorBrush(s.Wash);
            FooterBar.Background = new SolidColorBrush(s.Wash);
            HeaderDivider.Background = new SolidColorBrush(s.Divider);
            FooterBar.BorderBrush = new SolidColorBrush(s.Divider);
            TagPill.Background = new SolidColorBrush(s.TagBg);
            TagText.Foreground = new SolidColorBrush(s.TagFg);
        }
    }

    private void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_revealFull is null) UpdateWordCount();
    }

    private void UpdateWordCount(string? fullText = null)
    {
        var text = fullText ?? EditorBox.Text ?? string.Empty;
        var words = text.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
        WordCountText.Text = $"{words} {(words == 1 ? "word" : "words")} · {text.Length} chars";
    }

    private bool _readingAloud;

    private async void OnReadAloudClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_readingAloud)
            {
                _app.Audio.StopSpeaking();
                _readingAloud = false;
                ReadAloudBtn.Content = "▶ Read";
                StatusLineText.Text = "Stopped reading.";
                return;
            }

            FinishReveal();
            var text = EditorBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                StatusLineText.Text = "Write something first or click Scan Screen.";
                return;
            }

            _readingAloud = true;
            ReadAloudBtn.Content = "■ Stop";
            StatusLineText.Text = "Reading aloud in studio voice…";
            var cfg = _app.OneBrain.AudioConfig;
            await _app.Audio.SpeakAsync(Auther.Core.OneBrain.OneBrainSession.CleanTextForSpeech(text), cfg, _app.GetActiveTtsApiKey(cfg));
        }
        catch { }
        finally
        {
            _readingAloud = false;
            if (!_isClosed)
            {
                ReadAloudBtn.Content = "▶ Read";
                StatusLineText.Text = $"Finished reading · {DateTime.Now:t}";
            }
        }
    }

    private async void OnCaptureScreenClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            StatusLineText.Text = "Scanning desktop text via WinRT OCR…";
            var snap = await _app.ScreenReader.ReadScreenAsync();
            if (_isClosed) return;
            if (snap.Lines.Count == 0)
            {
                StatusLineText.Text = "No readable text found on screen.";
                return;
            }
            var title = string.IsNullOrWhiteSpace(snap.Foreground.WindowTitle) ? "Screen Capture" : snap.Foreground.WindowTitle;
            var body = string.Join("\n", snap.Lines.Take(40).Select(l => l.Text));
            ApplyNote($"Screen · {title}", body, append: false);
            PlayNoteEffects(body);
        }
        catch { }
    }

    private void OnTogglePinClicked(object sender, RoutedEventArgs e)
    {
        _pinnedTop = !_pinnedTop;
        if (AppWindow.Presenter is OverlappedPresenter p)
            p.IsAlwaysOnTop = _pinnedTop;
        PinTopBtn.Content = _pinnedTop ? "Pinned" : "Unpinned";
    }

    private void OnCopyClicked(object sender, RoutedEventArgs e)
    {
        FinishReveal();
        var dp = new DataPackage();
        dp.SetText(EditorBox.Text ?? string.Empty);
        Clipboard.SetContent(dp);
        StatusLineText.Text = "Copied note to clipboard.";
    }

    private void OnSaveMarkdownClicked(object sender, RoutedEventArgs e)
    {
        FinishReveal();
        try
        {
            var notesDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Auther Notes");
            Directory.CreateDirectory(notesDir);
            var safe = string.Concat((NoteTitleText.Text ?? "Note").Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')).Trim();
            if (string.IsNullOrWhiteSpace(safe)) safe = "AutherNote";
            var path = Path.Combine(notesDir, $"{safe}-{DateTime.Now:yyyyMMdd-HHmmss}.md");
            File.WriteAllText(path, $"# {NoteTitleText.Text}\n\n{EditorBox.Text}");
            StatusLineText.Text = $"Saved to {path}";
        }
        catch (Exception ex)
        {
            StatusLineText.Text = $"Could not save note: {ex.Message}";
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private static Color Hex(string hex)
    {
        var c = hex.TrimStart('#');
        return Color.FromArgb(255,
            Convert.ToByte(c[0..2], 16),
            Convert.ToByte(c[2..4], 16),
            Convert.ToByte(c[4..6], 16));
    }
}
