using System.Diagnostics;
using System.Numerics;
using Auther.App.Shell;
using Auther.Contracts;
using Auther.Drawing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;

namespace Auther.App.Windows;

/// <summary>
/// VSync-locked full-desktop click-through transparent WinUI 3 overlay window that animates
/// hand-drawn pen strokes smoothly and drops to 0% CPU once strokes finish settling.
/// </summary>
public sealed partial class DrawingOverlayWindow : Window
{
    private readonly App _app;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastTimeSec;
    private bool _hasContent;
    private bool _needsRender;

    public DrawingOverlayWindow(App app)
    {
        _app = app;
        InitializeComponent();

        TransparentBackdrop.MakeBorderlessTransparent(this, clickThrough: true);
        var display = _app.Capture.GetPrimaryDisplay();
        AppWindow.MoveAndResize(new RectInt32(display.OriginX, display.OriginY, display.WidthPx, display.HeightPx));

        _app.Overlay.FrameUpdated += (_, _) => DispatcherQueue.TryEnqueue(SyncVisibilityAndMarkDirty);

        _lastTimeSec = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnRenderFrame;
        Closed += (_, _) => CompositionTarget.Rendering -= OnRenderFrame;

        AppWindow.Hide();
    }

    private void SyncVisibilityAndMarkDirty()
    {
        var marks = _app.Overlay.CurrentMarks;
        var caption = _app.Overlay.CurrentLiveCaption;
        var nowHasContent = marks.Count > 0 || !string.IsNullOrWhiteSpace(caption);
        _hasContent = nowHasContent;
        _needsRender = true;

        if (!nowHasContent)
        {
            InkCanvas.Children.Clear();
            CaptionPill.Visibility = Visibility.Collapsed;
            AppWindow.Hide();
            _app.Hotkeys.EscapeCaptureEnabled = false;
            return;
        }

        _app.Hotkeys.EscapeCaptureEnabled = true;
        AppWindow.Show(false);
        if (!string.IsNullOrWhiteSpace(caption))
        {
            CaptionText.Text = caption;
            CaptionPill.Visibility = Visibility.Visible;
        }
        else
        {
            CaptionPill.Visibility = Visibility.Collapsed;
        }
        RenderMarks();
        _needsRender = marks.Any(m => m.Progress < 1.0);
    }

    private void OnRenderFrame(object? sender, object e)
    {
        var nowSec = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(nowSec - _lastTimeSec, 0.001, 0.05);
        _lastTimeSec = nowSec;

        if (!_hasContent || !_needsRender) return;

        _app.Overlay.Tick(dt);
        RenderMarks();
        _needsRender = _app.Overlay.CurrentMarks.Any(m => m.Progress < 1.0);
    }

    private void RenderMarks()
    {
        InkCanvas.Children.Clear();
        var display = _app.Capture.GetPrimaryDisplay();
        var scale = Math.Max(1.0, display.ScaleFactor);
        var marks = _app.Overlay.CurrentMarks;

        foreach (var mark in marks)
        {
            var el = mark.Element;
            var col = ParseHex(el.Color, (byte)Math.Clamp(mark.Opacity * 255.0, 0, 255));
            var strokeBrush = new SolidColorBrush(col);

            // Spotlights dim everything beneath them: four slabs around a clear hole (rendered first).
            if (el.Kind == DrawElementKind.Spotlight)
            {
                var sx = (CoordinateMath.ClampNorm(el.X) / 1000.0) * (display.WidthPx / scale);
                var sy = (CoordinateMath.ClampNorm(el.Y) / 1000.0) * (display.HeightPx / scale);
                var sw = Math.Max(30.0, (el.W / 1000.0) * (display.WidthPx / scale));
                var sh = Math.Max(30.0, (el.H / 1000.0) * (display.HeightPx / scale));
                var dim = new SolidColorBrush(Color.FromArgb((byte)(mark.Opacity * 140), 8, 8, 12));
                var dw = display.WidthPx / scale; var dh = display.HeightPx / scale;
                void DimSlab(double x, double y, double w, double h)
                {
                    if (w <= 0 || h <= 0) return;
                    var slab = new Border { Width = w, Height = h, Background = dim, IsHitTestVisible = false };
                    Canvas.SetLeft(slab, x); Canvas.SetTop(slab, y);
                    InkCanvas.Children.Add(slab);
                }
                DimSlab(0, 0, dw, Math.Max(0, sy - 5));
                DimSlab(0, sy + sh + 5, dw, Math.Max(0, dh - (sy + sh + 5)));
                DimSlab(0, Math.Max(0, sy - 5), Math.Max(0, sx - 5), sh + 10);
                DimSlab(sx + sw + 5, Math.Max(0, sy - 5), Math.Max(0, dw - (sx + sw + 5)), sh + 10);
                continue;
            }

            // Translucent highlighter wash.
            if (el.Kind == DrawElementKind.Wash)
            {
                var wx = (CoordinateMath.ClampNorm(el.X) / 1000.0) * (display.WidthPx / scale);
                var wy = (CoordinateMath.ClampNorm(el.Y) / 1000.0) * (display.HeightPx / scale);
                var ww = Math.Max(24.0, (el.W / 1000.0) * (display.WidthPx / scale));
                var wh = Math.Max(16.0, (el.H / 1000.0) * (display.HeightPx / scale));
                var wash = new Border
                {
                    Width = ww, Height = wh,
                    Background = new SolidColorBrush(Color.FromArgb((byte)(mark.Opacity * 42), col.R, col.G, col.B)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(wash, wx); Canvas.SetTop(wash, wy);
                InkCanvas.Children.Add(wash);
                continue;
            }

            // Handwritten-style text label.
            if (el.Kind == DrawElementKind.Text)
            {
                if (string.IsNullOrWhiteSpace(el.Label)) continue;
                var tx = (CoordinateMath.ClampNorm(el.X) / 1000.0) * (display.WidthPx / scale);
                var ty = (CoordinateMath.ClampNorm(el.Y) / 1000.0) * (display.HeightPx / scale);
                var fs = Math.Clamp(el.FontSize * (display.HeightPx / scale) / 1080.0, 11, 64);
                var tb = new TextBlock
                {
                    Text = el.Label,
                    Foreground = strokeBrush,
                    FontFamily = new FontFamily("Segoe Print"),
                    FontSize = fs,
                    Opacity = mark.Opacity,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(tb, tx); Canvas.SetTop(tb, ty);
                InkCanvas.Children.Add(tb);
                var underlay = new TextBlock
                {
                    Text = el.Label, Foreground = new SolidColorBrush(Color.FromArgb(180, 10, 10, 14)),
                    FontFamily = new FontFamily("Segoe Print"), FontSize = fs, Opacity = mark.Opacity * 0.8,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(underlay, tx - 1.5); Canvas.SetTop(underlay, ty - 1.5);
                InkCanvas.Children.Insert(InkCanvas.Children.Count - 1, underlay);
                continue;
            }

            // Numbered step badge: wobbly circle + centered digit.
            if (el.Kind == DrawElementKind.NumberBubble)
            {
                var nx = (CoordinateMath.ClampNorm(el.X) / 1000.0) * (display.WidthPx / scale);
                var ny = (CoordinateMath.ClampNorm(el.Y) / 1000.0) * (display.HeightPx / scale);
                var nr = Math.Max(14.0, Math.Clamp(el.FontSize * (display.HeightPx / scale) / 1080.0, 14, 60) * 0.95);
                var circle = ScreenPenMath.BuildWobblyCircle((float)nx, (float)ny, (float)nr, 36, el.Id.GetHashCode());
                var nbPoly = new Polyline
                {
                    Stroke = strokeBrush, StrokeThickness = 2.6,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                    Points = new PointCollection(), Opacity = mark.Opacity
                };
                foreach (var p in circle) nbPoly.Points.Add(new Point(p.X, p.Y));
                InkCanvas.Children.Add(nbPoly);
                var digit = string.IsNullOrWhiteSpace(el.Label) ? "1" : el.Label;
                var fs2 = Math.Clamp(el.FontSize * (display.HeightPx / scale) / 1080.0, 12, 56);
                var numTb = new TextBlock
                {
                    Text = digit, Foreground = strokeBrush,
                    FontFamily = new FontFamily("Segoe Print"), FontSize = fs2,
                    Opacity = mark.Opacity, IsHitTestVisible = false
                };
                numTb.Measure(new global::Windows.Foundation.Size(512, 256));
                Canvas.SetLeft(numTb, nx - numTb.DesiredSize.Width / 2);
                Canvas.SetTop(numTb, ny - numTb.DesiredSize.Height / 2 - fs2 * 0.08);
                InkCanvas.Children.Add(numTb);
                continue;
            }

            // Dedicated translucent Reading Spotlight bar for OCR reading & text highlights
            if (el.Kind == DrawElementKind.Highlight)
            {
                var hx = (CoordinateMath.ClampNorm(el.X) / 1000.0) * (display.WidthPx / scale) + (mark.OffsetX / scale);
                var hy = (CoordinateMath.ClampNorm(el.Y) / 1000.0) * (display.HeightPx / scale) + (mark.OffsetY / scale);
                var hw = Math.Max(36.0, (el.W / 1000.0) * (display.WidthPx / scale));
                var hh = Math.Max(22.0, (el.H / 1000.0) * (display.HeightPx / scale));
                var eased = ScreenPenMath.EaseOutCubic(mark.Progress);
                var animW = Math.Max(14.0, hw * eased);

                var band = new Border
                {
                    Width = animW + 12,
                    Height = hh + 8,
                    CornerRadius = new CornerRadius(7),
                    Background = new SolidColorBrush(Color.FromArgb((byte)(mark.Opacity * 58), col.R, col.G, col.B)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb((byte)(mark.Opacity * 210), col.R, col.G, col.B)),
                    BorderThickness = new Thickness(3, 1, 1, 1)
                };
                Canvas.SetLeft(band, Math.Max(0, hx - 6));
                Canvas.SetTop(band, Math.Max(0, hy - 4));
                InkCanvas.Children.Add(band);

                _app.CompanionCursor?.TrackScreenPixel(
                    display.OriginX + (hx + animW + 10) * scale,
                    display.OriginY + (hy + hh * 0.5) * scale,
                    "Reading…");

                if (!string.IsNullOrWhiteSpace(el.Label))
                {
                    var tag = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(238, 22, 22, 24)),
                        BorderBrush = strokeBrush,
                        BorderThickness = new Thickness(1.2),
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(9, 3, 9, 3),
                        Child = new TextBlock
                        {
                            Text = el.Label,
                            Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 245, 247)),
                            FontSize = 11.5,
                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                        }
                    };
                    Canvas.SetLeft(tag, Math.Max(10, hx));
                    Canvas.SetTop(tag, Math.Max(10, hy - 30));
                    InkCanvas.Children.Add(tag);
                }
                continue;
            }

            var pts = BuildDipPath(el, display, scale, (float)(mark.OffsetX / scale), (float)(mark.OffsetY / scale));
            var (visible, nib) = ScreenPenMath.EvaluateStroke(pts, mark.Progress);
            if (visible.Count >= 2)
            {
                var poly = new Polyline
                {
                    Stroke = strokeBrush,
                    StrokeThickness = Math.Max(2.5, el.StrokeWidth),
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Points = new PointCollection()
                };
                foreach (var p in visible)
                    poly.Points.Add(new Point(p.X, p.Y));
                InkCanvas.Children.Add(poly);
            }

            if (nib.IsDown)
            {
                var nibDot = new Ellipse
                {
                    Width = 12,
                    Height = 12,
                    Fill = strokeBrush,
                    Stroke = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
                    StrokeThickness = 2
                };
                Canvas.SetLeft(nibDot, nib.ScreenX - 6);
                Canvas.SetTop(nibDot, nib.ScreenY - 6);
                InkCanvas.Children.Add(nibDot);

                _app.CompanionCursor?.TrackScreenPixel(
                    display.OriginX + nib.ScreenX * scale,
                    display.OriginY + nib.ScreenY * scale,
                    "Drawing…");
            }

            if (!string.IsNullOrWhiteSpace(el.Label) && visible.Count > 0)
            {
                var anchor = visible[0];
                var pill = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(238, 22, 22, 24)),
                    BorderBrush = strokeBrush,
                    BorderThickness = new Thickness(1.4),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 4, 10, 4),
                    Child = new TextBlock
                    {
                        Text = el.Label,
                        Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 245, 247)),
                        FontSize = 12,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                    }
                };
                Canvas.SetLeft(pill, Math.Max(10, anchor.X));
                Canvas.SetTop(pill, Math.Max(10, anchor.Y - 34));
                InkCanvas.Children.Add(pill);
            }
        }
    }

    private static IReadOnlyList<Vector2> BuildDipPath(DrawElement el, DisplayInfo display, double scale, float ox, float oy)
    {
        float ToDipX(double normX) => (float)((CoordinateMath.ClampNorm(normX) / 1000.0) * (display.WidthPx / scale)) + ox;
        float ToDipY(double normY) => (float)((CoordinateMath.ClampNorm(normY) / 1000.0) * (display.HeightPx / scale)) + oy;

        switch (el.Kind)
        {
            case DrawElementKind.Box:
                var bx = ToDipX(el.X);
                var by = ToDipY(el.Y);
                var bw = MathF.Max(24f, (float)((el.W / 1000.0) * (display.WidthPx / scale)));
                var bh = MathF.Max(24f, (float)((el.H / 1000.0) * (display.HeightPx / scale)));
                return ScreenPenMath.BuildWobblyRect(bx, by, bw, bh, el.Id.GetHashCode());

            case DrawElementKind.Circle:
                var cx = ToDipX(el.X);
                var cy = ToDipY(el.Y);
                var rad = MathF.Max(22f, (float)((el.Radius / 1000.0) * (Math.Min(display.WidthPx, display.HeightPx) / scale)));
                return ScreenPenMath.BuildWobblyCircle(cx, cy, rad, 42, el.Id.GetHashCode());

            case DrawElementKind.Arrow:
                var from = new Vector2(ToDipX(el.FromX), ToDipY(el.FromY));
                var to = new Vector2(ToDipX(el.ToX), ToDipY(el.ToY));
                var (shaft, head) = ScreenPenMath.BuildCurvedArrow(from, to);
                return shaft.Concat(head).ToList();

            case DrawElementKind.Underline:
                var u1x = ToDipX(el.X); var u1y = ToDipY(el.Y + el.H * 0.5);
                var u2x = ToDipX(el.X + el.W); var u2y = ToDipY(el.Y + el.H * 0.5);
                return ScreenPenMath.BuildWavyUnderline(u1x, u1y, u2x, u2y);

            default:
                return ScreenPenMath.BuildWobblyCircle(ToDipX(el.X), ToDipY(el.Y), 24f, 28, el.Id.GetHashCode());
        }
    }

    private static Color ParseHex(string hex, byte alpha)
    {
        var clean = (hex ?? "#2D5BE3").TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return Color.FromArgb(alpha, r, g, b);
        }
        return Color.FromArgb(alpha, 45, 91, 227);
    }
}
