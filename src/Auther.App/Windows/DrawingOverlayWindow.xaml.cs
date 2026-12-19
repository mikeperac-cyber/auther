using System.Diagnostics;
using System.Numerics;
using Auther.App.Shell;
using Auther.Contracts;
using Auther.Core.OneBrain;
using Auther.Drawing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Windowing;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;

namespace Auther.App.Windows;

/// <summary>
/// VSync-locked click-through transparent WinUI 3 overlay window spanning the full virtual
/// desktop (all monitors). Animates hand-drawn pen strokes smoothly and drops to 0% CPU once
/// strokes finish settling. Each mark is rendered on the display it was created on via its
/// normalized 0-1000 coordinates.
/// </summary>
public sealed partial class DrawingOverlayWindow : Window
{
    private readonly App _app;
    private List<DisplayInfo> _displays = new();
    private int _unionMinX;
    private int _unionMinY;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastTimeSec;
    private bool _hasContent;
    private bool _needsRender;

    public DrawingOverlayWindow(App app)
    {
        _app = app;
        InitializeComponent();

        TransparentBackdrop.MakeBorderlessTransparent(this, clickThrough: true);
        LayoutForDisplays();

        _app.Overlay.FrameUpdated += (_, _) => DispatcherQueue.TryEnqueue(SyncVisibilityAndMarkDirty);

        _lastTimeSec = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnRenderFrame;
        Closed += (_, _) => CompositionTarget.Rendering -= OnRenderFrame;

        AppWindow.Hide();
    }

    /// <summary>Enumerates the current displays and spans the window over their union.</summary>
    private void LayoutForDisplays()
    {
        _displays = _app.Capture.GetDisplays().ToList();
        if (_displays.Count == 0)
            _displays.Add(_app.Capture.GetPrimaryDisplay());

        _unionMinX = _displays.Min(d => d.OriginX);
        _unionMinY = _displays.Min(d => d.OriginY);
        var maxX = _displays.Max(d => d.OriginX + d.WidthPx);
        var maxY = _displays.Max(d => d.OriginY + d.HeightPx);
        _displaySignature = SignatureOf(_displays);
        AppWindow.MoveAndResize(new RectInt32(_unionMinX, _unionMinY, maxX - _unionMinX, maxY - _unionMinY));
    }

    // Marks carry the display they were drawn on, so the window must follow resolution and arrangement
    // changes instead of keeping the layout it snapshotted at startup. This Windows App SDK has no
    // DisplayArea.Changed event, so the topology is compared cheaply once a second while frames render.
    private string _displaySignature = string.Empty;
    private double _nextTopologyCheckSec;

    private static string SignatureOf(IEnumerable<DisplayInfo> displays) =>
        string.Join("|", displays.Select(d => $"{d.DeviceName}:{d.OriginX},{d.OriginY},{d.WidthPx}x{d.HeightPx}"));

    private DisplayInfo ResolveDisplay(string? displayName)
    {
        if (!string.IsNullOrEmpty(displayName))
        {
            var match = _displays.FirstOrDefault(d =>
                string.Equals(d.DeviceName, displayName, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return _app.Capture.GetActiveDisplay();
    }

    private DisplayInfo ResolveDisplay(DrawElement el) => ResolveDisplay(el.DisplayName);

    // The overlay spans all monitors but XAML lays it out at one scale: the window's rasterization scale.
    private double WindowScale() => InkCanvas.XamlRoot?.RasterizationScale ?? _app.Capture.GetPrimaryDisplay().ScaleFactor;

    private void SyncVisibilityAndMarkDirty()
    {
        var marks = _app.Overlay.CurrentMarks;
        var caption = _app.Overlay.CurrentLiveCaption;
        var flash = _app.Overlay.CurrentFlash;
        var nowHasContent = marks.Count > 0 || !string.IsNullOrWhiteSpace(caption) || flash is not null;
        _hasContent = nowHasContent;
        _needsRender = true;

        if (!nowHasContent)
        {
            InkCanvas.Children.Clear();
            CaptionPill.Visibility = Visibility.Collapsed;
            if (AppWindow.IsVisible) AppWindow.Hide();
            _app.Hotkeys.EscapeCaptureEnabled = false;
            return;
        }

        _app.Hotkeys.EscapeCaptureEnabled = true;
        if (!string.IsNullOrWhiteSpace(caption))
        {
            UpdateCaptionText(caption);
            CaptionPill.Visibility = Visibility.Visible;
        }
        else
        {
            CaptionPill.Visibility = Visibility.Collapsed;
        }

        // Pixels are painted once per frame in OnRenderFrame, not here as well; only a window that is
        // currently hidden is painted before it is shown, so it never flashes up blank.
        if (!AppWindow.IsVisible)
        {
            RenderMarks();
            AppWindow.Show(false);
        }
        _needsRender = marks.Any(m => m.Progress < 1.0) || flash is not null;
    }

    private DispatcherQueueTimer? _captionTimer;
    private static readonly SolidColorBrush SpokenBrush = new(Color.FromArgb(255, 0xF5, 0xF5, 0xF7));
    private static readonly SolidColorBrush UpcomingBrush = new(Color.FromArgb(255, 0x8E, 0x8E, 0x93));

    /// <summary>Spoken-reply captions light up word by word; other captions show as plain text.</summary>
    private void UpdateCaptionText(string caption)
    {
        if (caption != _app.SpokenCaption)
        {
            _captionTimer?.Stop();
            CaptionText.Text = caption;
            return;
        }
        var words = caption.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var spoken = CaptionWordTimer.WordsSpokenAt(caption, DateTimeOffset.UtcNow - _app.SpokenCaptionAt, _app.OneBrain.AudioConfig.SpeechRate);
        CaptionText.Inlines.Clear();
        CaptionText.Inlines.Add(new Run { Text = string.Join(' ', words.Take(spoken)) + (spoken > 0 && spoken < words.Length ? " " : ""), Foreground = SpokenBrush });
        CaptionText.Inlines.Add(new Run { Text = string.Join(' ', words.Skip(spoken)), Foreground = UpcomingBrush });
        if (spoken >= words.Length) { _captionTimer?.Stop(); return; }
        if (_captionTimer is null)
        {
            _captionTimer = DispatcherQueue.CreateTimer();
            _captionTimer.Interval = TimeSpan.FromMilliseconds(50);
            _captionTimer.Tick += (_, _) =>
            {
                if (_app.Overlay.CurrentLiveCaption is { } c) UpdateCaptionText(c);
                else _captionTimer.Stop();
            };
        }
        _captionTimer.Start();
    }

    private void OnRenderFrame(object? sender, object e)
    {
        var nowSec = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(nowSec - _lastTimeSec, 0.001, 0.05);
        _lastTimeSec = nowSec;

        if (nowSec >= _nextTopologyCheckSec)
        {
            _nextTopologyCheckSec = nowSec + 1.0;
            if (SignatureOf(_app.Capture.GetDisplays()) != _displaySignature)
            {
                LayoutForDisplays();
                _needsRender = true;
            }
        }

        if (!_hasContent || !_needsRender) return;

        _app.Overlay.Tick(dt);
        RenderMarks();
        _needsRender = _app.Overlay.CurrentMarks.Any(m => m.Progress < 1.0) || _app.Overlay.CurrentFlash is not null;
    }

    private void RenderMarks()
    {
        InkCanvas.Children.Clear();
        MarkRenderer.Render(InkCanvas, _app.Overlay.CurrentMarks,
            el =>
            {
                var d = ResolveDisplay(el);
                return ScreenPenMath.DisplayDipRect(d, _unionMinX, _unionMinY, WindowScale());
            },
            pxPerDip: WindowScale(),
            trackDip: (el, x, y, label) =>
            {
                var d = ResolveDisplay(el);
                var scale = WindowScale();
                var (ox, oy, _, _) = ScreenPenMath.DisplayDipRect(d, _unionMinX, _unionMinY, scale);
                _app.CompanionCursor?.TrackScreenPixel(d.OriginX + (x - ox) * scale, d.OriginY + (y - oy) * scale, label);
            });

        // Click-target flash ring (fires on every dispatched click).
        if (_app.Overlay.CurrentFlash is { } flash)
        {
            var fd = ResolveDisplay(flash.DisplayName);
            var (fox, foy, fw, fh) = ScreenPenMath.DisplayDipRect(fd, _unionMinX, _unionMinY, WindowScale());
            var fx = fox + (CoordinateMath.ClampNorm(flash.Point.X) / 1000.0) * fw;
            var fy = foy + (CoordinateMath.ClampNorm(flash.Point.Y) / 1000.0) * fh;
            var ringColor = flash.Button == "right"
                ? Color.FromArgb(255, 255, 170, 60)
                : Color.FromArgb(255, 80, 200, 120);
            var ring = new Ellipse
            {
                Width = 34, Height = 34,
                Stroke = new SolidColorBrush(ringColor),
                StrokeThickness = 3,
                IsHitTestVisible = false,
                Opacity = 0.9
            };
            Canvas.SetLeft(ring, fx - 17);
            Canvas.SetTop(ring, fy - 17);
            InkCanvas.Children.Add(ring);
            var dot = new Ellipse
            {
                Width = 8, Height = 8,
                Fill = new SolidColorBrush(ringColor),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, fx - 4);
            Canvas.SetTop(dot, fy - 4);
            InkCanvas.Children.Add(dot);
        }
    }
}
