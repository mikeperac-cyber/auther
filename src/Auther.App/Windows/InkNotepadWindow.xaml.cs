using Auther.App.Shell;
using Auther.Contracts;
using Auther.Platform;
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
    private CancellationTokenSource? _writeCts;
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
            try { _writeCts?.Cancel(); } catch { }
            try { _writeCts?.Dispose(); } catch { }
        };
    }

    public NormalizedPoint GetWindowCenterNormalized()
    {
        var display = _app.Capture.GetPrimaryDisplay();
        var pos = AppWindow.Position;
        var sz = AppWindow.Size;
        return CoordinateMath.PixelToNorm(pos.X + sz.Width / 2, pos.Y + sz.Height / 3, display);
    }

    public async Task WriteAnimatedAsync(string title, string markdown, bool append)
    {
        _writeCts?.Cancel();
        _writeCts = new CancellationTokenSource();
        var ct = _writeCts.Token;

        NoteTitleText.Text = string.IsNullOrWhiteSpace(title) ? "Auther Ink Note" : title;
        StatusLineText.Text = "Auther is writing…";
        TagText.Text = "WRITING";

        if (!append)
            EditorBox.Text = string.Empty;
        else if (!string.IsNullOrEmpty(EditorBox.Text))
            EditorBox.Text += "\n\n";

        // Glide the Companion Cursor right over to the floating notepad while writing!
        _app.CompanionCursor?.FlyToNormalizedTarget(GetWindowCenterNormalized(), "Writing note…", Math.Clamp(markdown.Length * 22 + 900, 1500, 7000));
        _app.Foley.PlayStrokeFoley(340);

        var chunkSize = markdown.Length > 240 ? 4 : 2;
        for (var i = 0; i < markdown.Length && !ct.IsCancellationRequested && !_isClosed; i += chunkSize)
        {
            var len = Math.Min(chunkSize, markdown.Length - i);
            EditorBox.Text += markdown.Substring(i, len);
            EditorBox.SelectionStart = EditorBox.Text.Length;
            try { await Task.Delay(16, ct); } catch (OperationCanceledException) { break; }
        }

        if (_isClosed) return;
        TagText.Text = "INK NOTE";
        StatusLineText.Text = $"Updated {DateTime.Now:t} · Click any swatch to change paper";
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
        var text = EditorBox.Text ?? string.Empty;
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
            await WriteAnimatedAsync($"Screen · {title}", body, append: false);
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
        var dp = new DataPackage();
        dp.SetText(EditorBox.Text ?? string.Empty);
        Clipboard.SetContent(dp);
        StatusLineText.Text = "Copied note to clipboard.";
    }

    private void OnSaveMarkdownClicked(object sender, RoutedEventArgs e)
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

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        _writeCts?.Cancel();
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
