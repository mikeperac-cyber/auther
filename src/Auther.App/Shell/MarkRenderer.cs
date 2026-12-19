using System.Numerics;
using Auther.Contracts;
using Auther.Drawing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Auther.App.Shell;

/// <summary>Draws tracked pen marks onto a XAML canvas; shared by the screen overlay and the board window.</summary>
internal static class MarkRenderer
{
    private static readonly FontFamily HandFont = new("Segoe Print");

    // One brush per colour (alpha included) instead of a new one per element per frame; the cache is only
    // touched on the UI thread and stays small: a handful of mark colours times the fade's alpha steps.
    private static readonly Dictionary<Color, SolidColorBrush> BrushCache = new();

    private static SolidColorBrush Brush(Color color)
    {
        if (!BrushCache.TryGetValue(color, out var brush))
        {
            brush = new SolidColorBrush(color);
            BrushCache[color] = brush;
        }
        return brush;
    }

    /// <param name="dipRect">The DIP rect (on <paramref name="canvas"/>) that an element's 0–1000 coordinates span.</param>
    /// <param name="pxPerDip">Converts scroll offsets (pixels) to DIPs.</param>
    /// <param name="minTextRefDip">Floor for the height text sizes scale against, so small canvases keep readable text.</param>
    /// <param name="trackDip">Called with the pen position (canvas DIPs) so a cursor can follow it.</param>
    public static void Render(
        Canvas canvas,
        IReadOnlyList<TrackedOverlayMark> marks,
        Func<DrawElement, (double X, double Y, double W, double H)> dipRect,
        double opacityScale = 1,
        double pxPerDip = 1,
        double minTextRefDip = 0,
        Action<DrawElement, double, double, string>? trackDip = null)
    {
        foreach (var mark in marks)
        {
            var el = mark.Element;
            var opacity = mark.Opacity * opacityScale;
            var scale = pxPerDip;
            var (oxDip, oyDip, wDip, hDip) = dipRect(el);
            var textH = Math.Max(hDip, minTextRefDip);

            double ToX(double norm) => oxDip + (CoordinateMath.ClampNorm(norm) / 1000.0) * wDip;
            double ToY(double norm) => oyDip + (CoordinateMath.ClampNorm(norm) / 1000.0) * hDip;

            var col = ParseHex(el.Color, (byte)Math.Clamp(opacity * 255.0, 0, 255));
            var strokeBrush = Brush(col);

            // Spotlights dim everything beneath them: four slabs around a clear hole (rendered first).
            if (el.Kind == DrawElementKind.Spotlight)
            {
                var sx = ToX(el.X);
                var sy = ToY(el.Y);
                var sw = Math.Max(30.0, (el.W / 1000.0) * wDip);
                var sh = Math.Max(30.0, (el.H / 1000.0) * hDip);
                var dim = Brush(Color.FromArgb((byte)(opacity * 140), 8, 8, 12));
                void DimSlab(double x, double y, double w, double h)
                {
                    if (w <= 0 || h <= 0) return;
                    var slab = new Border { Width = w, Height = h, Background = dim, IsHitTestVisible = false };
                    Canvas.SetLeft(slab, x); Canvas.SetTop(slab, y);
                    canvas.Children.Add(slab);
                }
                DimSlab(oxDip, oyDip, wDip, Math.Max(0, sy - 5 - oyDip));
                DimSlab(oxDip, sy + sh + 5, wDip, Math.Max(0, oyDip + hDip - (sy + sh + 5)));
                DimSlab(oxDip, Math.Max(oyDip, sy - 5), Math.Max(0, sx - 5 - oxDip), sh + 10);
                DimSlab(sx + sw + 5, Math.Max(oyDip, sy - 5), Math.Max(0, oxDip + wDip - (sx + sw + 5)), sh + 10);
                continue;
            }

            // Translucent highlighter wash.
            if (el.Kind == DrawElementKind.Wash)
            {
                var wx = ToX(el.X);
                var wy = ToY(el.Y);
                var ww = Math.Max(24.0, (el.W / 1000.0) * wDip);
                var wh = Math.Max(16.0, (el.H / 1000.0) * hDip);
                var wash = new Border
                {
                    Width = ww, Height = wh,
                    Background = Brush(Color.FromArgb((byte)(opacity * 42), col.R, col.G, col.B)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(wash, wx); Canvas.SetTop(wash, wy);
                canvas.Children.Add(wash);
                continue;
            }

            // Handwritten-style text label.
            if (el.Kind == DrawElementKind.Text)
            {
                if (string.IsNullOrWhiteSpace(el.Label)) continue;
                var tx = ToX(el.X);
                var ty = ToY(el.Y);
                var fs = Math.Clamp(el.FontSize * textH / 1080.0, 11, 64);
                var tb = new TextBlock
                {
                    Text = el.Label,
                    Foreground = strokeBrush,
                    FontFamily = HandFont,
                    FontSize = fs,
                    Opacity = opacity,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(tb, tx); Canvas.SetTop(tb, ty);
                canvas.Children.Add(tb);
                var underlay = new TextBlock
                {
                    Text = el.Label, Foreground = Brush(Color.FromArgb(180, 10, 10, 14)),
                    FontFamily = HandFont, FontSize = fs, Opacity = opacity * 0.8,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(underlay, tx - 1.5); Canvas.SetTop(underlay, ty - 1.5);
                canvas.Children.Insert(canvas.Children.Count - 1, underlay);
                continue;
            }

            // Numbered step badge: wobbly circle + centered digit.
            if (el.Kind == DrawElementKind.NumberBubble)
            {
                var nx = ToX(el.X);
                var ny = ToY(el.Y);
                var nr = Math.Max(14.0, Math.Clamp(el.FontSize * textH / 1080.0, 14, 60) * 0.95);
                var circle = ScreenPenMath.BuildWobblyCircle((float)nx, (float)ny, (float)nr, 36, el.Id.GetHashCode());
                var nbPoly = new Polyline
                {
                    Stroke = strokeBrush, StrokeThickness = 2.6,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                    Points = new PointCollection(), Opacity = opacity
                };
                foreach (var p in circle) nbPoly.Points.Add(new Point(p.X, p.Y));
                canvas.Children.Add(nbPoly);
                var digit = string.IsNullOrWhiteSpace(el.Label) ? "1" : el.Label;
                var fs2 = Math.Clamp(el.FontSize * textH / 1080.0, 12, 56);
                var numTb = new TextBlock
                {
                    Text = digit, Foreground = strokeBrush,
                    FontFamily = HandFont, FontSize = fs2,
                    Opacity = opacity, IsHitTestVisible = false
                };
                numTb.Measure(new global::Windows.Foundation.Size(512, 256));
                Canvas.SetLeft(numTb, nx - numTb.DesiredSize.Width / 2);
                Canvas.SetTop(numTb, ny - numTb.DesiredSize.Height / 2 - fs2 * 0.08);
                canvas.Children.Add(numTb);
                continue;
            }

            // Dedicated translucent Reading Spotlight bar for OCR reading & text highlights
            if (el.Kind == DrawElementKind.Highlight)
            {
                var hx = ToX(el.X) + (mark.OffsetX / scale);
                var hy = ToY(el.Y) + (mark.OffsetY / scale);
                var hw = Math.Max(36.0, (el.W / 1000.0) * wDip);
                var hh = Math.Max(22.0, (el.H / 1000.0) * hDip);
                var eased = ScreenPenMath.EaseOutCubic(mark.Progress);
                var animW = Math.Max(14.0, hw * eased);

                var band = new Border
                {
                    Width = animW + 12,
                    Height = hh + 8,
                    CornerRadius = new CornerRadius(7),
                    Background = Brush(Color.FromArgb((byte)(opacity * 58), col.R, col.G, col.B)),
                    BorderBrush = Brush(Color.FromArgb((byte)(opacity * 210), col.R, col.G, col.B)),
                    BorderThickness = new Thickness(3, 1, 1, 1)
                };
                Canvas.SetLeft(band, Math.Max(oxDip, hx - 6));
                Canvas.SetTop(band, Math.Max(oyDip, hy - 4));
                canvas.Children.Add(band);

                trackDip?.Invoke(el, hx, hy, "Reading…");

                if (!string.IsNullOrWhiteSpace(el.Label))
                {
                    var tag = new Border
                    {
                        Background = Brush(Color.FromArgb(238, 22, 22, 24)),
                        BorderBrush = strokeBrush,
                        BorderThickness = new Thickness(1.2),
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(9, 3, 9, 3),
                        Child = new TextBlock
                        {
                            Text = el.Label,
                            Foreground = Brush(Color.FromArgb(255, 245, 245, 247)),
                            FontSize = 11.5,
                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                        }
                    };
                    Canvas.SetLeft(tag, Math.Max(oxDip + 10, hx));
                    Canvas.SetTop(tag, Math.Max(oyDip + 10, hy - 30));
                    canvas.Children.Add(tag);
                }
                continue;
            }

            var pts = BuildDipPath(el, wDip, hDip, (float)(mark.OffsetX / scale), (float)(mark.OffsetY / scale), (float)oxDip, (float)oyDip);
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
                canvas.Children.Add(poly);
            }

            if (nib.IsDown)
            {
                var nibDot = new Ellipse
                {
                    Width = 12,
                    Height = 12,
                    Fill = strokeBrush,
                    Stroke = Brush(Color.FromArgb(255, 255, 255, 255)),
                    StrokeThickness = 2
                };
                Canvas.SetLeft(nibDot, nib.ScreenX - 6);
                Canvas.SetTop(nibDot, nib.ScreenY - 6);
                canvas.Children.Add(nibDot);

                trackDip?.Invoke(el, nib.ScreenX, nib.ScreenY, "Drawing…");
            }

            if (!string.IsNullOrWhiteSpace(el.Label) && visible.Count > 0)
            {
                var anchor = visible[0];
                var pill = new Border
                {
                    Background = Brush(Color.FromArgb(238, 22, 22, 24)),
                    BorderBrush = strokeBrush,
                    BorderThickness = new Thickness(1.4),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 4, 10, 4),
                    Child = new TextBlock
                    {
                        Text = el.Label,
                        Foreground = Brush(Color.FromArgb(255, 245, 245, 247)),
                        FontSize = 12,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                    }
                };
                Canvas.SetLeft(pill, Math.Max(oxDip + 10, anchor.X));
                Canvas.SetTop(pill, Math.Max(oyDip + 10, anchor.Y - 34));
                canvas.Children.Add(pill);
            }
        }
    }

    private static IReadOnlyList<Vector2> BuildDipPath(
        DrawElement el, double w, double h, float ox, float oy, float originDipX, float originDipY)
    {
        float ToDipX(double normX) => (float)((CoordinateMath.ClampNorm(normX) / 1000.0) * w) + ox + originDipX;
        float ToDipY(double normY) => (float)((CoordinateMath.ClampNorm(normY) / 1000.0) * h) + oy + originDipY;

        switch (el.Kind)
        {
            case DrawElementKind.Box:
                var bx = ToDipX(el.X);
                var by = ToDipY(el.Y);
                var bw = MathF.Max(24f, (float)((el.W / 1000.0) * w));
                var bh = MathF.Max(24f, (float)((el.H / 1000.0) * h));
                return ScreenPenMath.BuildWobblyRect(bx, by, bw, bh, el.Id.GetHashCode());

            case DrawElementKind.Circle:
                var cx = ToDipX(el.X);
                var cy = ToDipY(el.Y);
                var rad = MathF.Max(22f, (float)((el.Radius / 1000.0) * Math.Min(w, h)));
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

    internal static Color ParseHex(string hex, byte alpha)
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
