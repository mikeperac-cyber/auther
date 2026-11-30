using System.Numerics;
using Auther.Contracts;
using Auther.Platform;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Auther.Drawing;

/// <summary>
/// Full-desktop Direct2D/DirectWrite overlay canvas with animated pen strokes,
/// nib pose indicator, synced live captions, scroll-following, and click-target flash rings.
/// </summary>
public sealed class ScreenDrawingOverlay : IOverlayCanvas
{
    private readonly IScreenCaptureService _capture;
    private readonly IScreenScrollFollower _scrollFollower;
    private readonly DrawingFoleySynthesizer _foley;
    private readonly ScrollFollowController _controller = new();
    private readonly object _stateLock = new();
    private IReadOnlyList<PixelRect> _interactiveRects = [];
    private string? _liveCaption;
    private (NormalizedPoint Point, string Button, DateTimeOffset ExpiresAt)? _flashTarget;
    private ID2D1Factory1? _d2dFactory;
    private IDWriteFactory? _dwriteFactory;
    private bool _disposed;

    public event EventHandler? FrameUpdated;

    public ScreenDrawingOverlay(
        IScreenCaptureService capture,
        IScreenScrollFollower scrollFollower,
        DrawingFoleySynthesizer foley)
    {
        _capture = capture;
        _scrollFollower = scrollFollower;
        _foley = foley;
        _scrollFollower.Scrolled += OnScrolled;
        TryInitializeDirect2D();
    }

    public bool IsDirect2DReady => _d2dFactory is not null;
    public string? CurrentLiveCaption => _liveCaption;
    public IReadOnlyList<TrackedOverlayMark> CurrentMarks => _controller.Snapshot();
    public IReadOnlyList<PixelRect> InteractiveRects { get { lock (_stateLock) return _interactiveRects; } }

    private void TryInitializeDirect2D()
    {
        try
        {
            _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>();
            _dwriteFactory = DWrite.DWriteCreateFactory<IDWriteFactory>();
        }
        catch
        {
            // Headless / CI environment without GPU device still supports full state/math pipeline
        }
    }

    public void ShowElements(IReadOnlyList<DrawElement> elements, string? liveCaption = null)
    {
        if (elements.Any(e => e.Kind == DrawElementKind.Clear))
        {
            Clear();
            return;
        }

        _controller.SetMarks(elements);
        if (liveCaption is not null) _liveCaption = liveCaption;
        if (elements.Count > 0) _foley.PlayStrokeFoley(240);
        FrameUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void AppendElements(IReadOnlyList<DrawElement> elements, string? liveCaption = null)
    {
        if (elements.Count == 0) return;
        _controller.AppendMarks(elements);
        if (liveCaption is not null) _liveCaption = liveCaption;
        _foley.PlayStrokeFoley(240);
        FrameUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _controller.Clear();
        _liveCaption = null;
        FrameUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void FlashClickTarget(NormalizedPoint point, string button = "left")
    {
        lock (_stateLock)
        {
            _flashTarget = (NormalizedPoint.Clamped(point.X, point.Y), button, DateTimeOffset.UtcNow.AddMilliseconds(650));
        }
        FrameUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SetInteractiveRects(IReadOnlyList<PixelRect> rects)
    {
        lock (_stateLock) _interactiveRects = rects.ToList();
    }

    public void SetLiveCaption(string? caption)
    {
        _liveCaption = caption;
        FrameUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyScrollDelta(ScreenScrollDelta delta)
    {
        var display = _capture.GetPrimaryDisplay();
        _controller.ApplyScrollDelta(delta, display);
        FrameUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void Tick(double deltaSeconds)
    {
        _controller.AdvanceAnimations(deltaSeconds);
        lock (_stateLock)
        {
            if (_flashTarget is { } f && f.ExpiresAt <= DateTimeOffset.UtcNow)
                _flashTarget = null;
        }
        FrameUpdated?.Invoke(this, EventArgs.Empty);
    }

    private readonly Dictionary<int, IDWriteTextFormat> _textFormats = new();

    /// <summary>Renders active animated marks onto a Direct2D render target.</summary>
    public void RenderToTarget(ID2D1RenderTarget rt, DisplayInfo display)
    {
        rt.BeginDraw();
        rt.Clear(new Color4(0, 0, 0, 0));

        var marks = _controller.Snapshot();

        // Spotlights dim everything beneath them, so they render before all other marks.
        foreach (var mark in marks)
        {
            if (mark.Element.Kind == DrawElementKind.Spotlight)
                RenderSpotlight(rt, mark.Element, display, mark.Opacity);
        }

        foreach (var mark in marks)
        {
            var el = mark.Element;
            if (el.Kind == DrawElementKind.Spotlight) continue;

            switch (el.Kind)
            {
                case DrawElementKind.Wash:
                case DrawElementKind.Highlight:
                    RenderWash(rt, el, display, mark.Opacity);
                    continue;
                case DrawElementKind.Text:
                    RenderTextMark(rt, el, display, mark.Opacity);
                    continue;
                case DrawElementKind.NumberBubble:
                    RenderNumberBubble(rt, el, display, mark.Opacity);
                    continue;
            }

            var color = ParseHexColor(el.Color, (float)mark.Opacity);
            using var brush = rt.CreateSolidColorBrush(color);
            var strokeW = (float)Math.Max(1.5, el.StrokeWidth);

            var path = BuildPixelPath(el, display, (float)mark.OffsetX, (float)mark.OffsetY);
            var (visible, nib) = ScreenPenMath.EvaluateStroke(path, mark.Progress);
            for (var i = 1; i < visible.Count; i++)
            {
                rt.DrawLine(visible[i - 1], visible[i], brush, strokeW);
            }

            if (nib.IsDown)
            {
                using var nibBrush = rt.CreateSolidColorBrush(new Color4(0.12f, 0.14f, 0.18f, 0.92f));
                rt.FillEllipse(new Ellipse(new Vector2((float)nib.ScreenX, (float)nib.ScreenY), 5.5f, 5.5f), nibBrush);
            }

            // Handwritten label anchored near the mark (HeyClicky text()/tag() equivalents).
            if (!string.IsNullOrWhiteSpace(el.Label) && el.Kind is not DrawElementKind.Highlight)
            {
                var (lx, ly) = LabelAnchorPixel(el, display, (float)mark.OffsetX, (float)mark.OffsetY);
                DrawLabelText(rt, lx, ly, el.Label!, el.FontSize, el.Color, (float)mark.Opacity, display);
            }
        }

        if (_flashTarget is { } flash)
        {
            var px = CoordinateMath.NormToPixel(flash.Point, display);
            using var ringBrush = rt.CreateSolidColorBrush(new Color4(0.15f, 0.45f, 0.98f, 0.85f));
            rt.DrawEllipse(new Ellipse(new Vector2(px.X, px.Y), 18f, 18f), ringBrush, 3f);
        }

        rt.EndDraw();
    }

    private void RenderWash(ID2D1RenderTarget rt, DrawElement el, DisplayInfo display, double opacity)
    {
        var rect = CoordinateMath.NormRectToPixel(new NormalizedRect(el.X, el.Y, el.W, el.H), display);
        using var brush = rt.CreateSolidColorBrush(ParseHexColor(el.Color, (float)(0.16 * opacity)));
        rt.FillRectangle(new Rect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height), brush);
    }

    private void RenderSpotlight(ID2D1RenderTarget rt, DrawElement el, DisplayInfo display, double opacity)
    {
        var hole = CoordinateMath.NormRectToPixel(new NormalizedRect(el.X, el.Y, el.W, el.H), display);
        var pad = 6f;
        var hx = (float)hole.X - pad; var hy = (float)hole.Y - pad;
        var hw = (float)hole.Width + pad * 2; var hh = (float)hole.Height + pad * 2;
        using var brush = rt.CreateSolidColorBrush(new Color4(0.02f, 0.02f, 0.04f, (float)(0.55 * opacity)));
        var x1 = (float)display.OriginX; var y1 = (float)display.OriginY;
        var x2 = (float)(display.OriginX + display.WidthPx); var y2 = (float)(display.OriginY + display.HeightPx);
        // Four dim slabs around the clear hole.
        rt.FillRectangle(new Rect(x1, y1, x2, hy), brush);
        rt.FillRectangle(new Rect(x1, hy + hh, x2, y2), brush);
        rt.FillRectangle(new Rect(x1, hy, hx, hy + hh), brush);
        rt.FillRectangle(new Rect(hx + hw, hy, x2, hy + hh), brush);
    }

    private void RenderTextMark(ID2D1RenderTarget rt, DrawElement el, DisplayInfo display, double opacity)
    {
        if (string.IsNullOrWhiteSpace(el.Label)) return;
        var pt = CoordinateMath.NormToPixel(new NormalizedPoint(el.X, el.Y), display);
        DrawLabelText(rt, pt.X, pt.Y, el.Label, el.FontSize, el.Color, (float)opacity, display);
    }

    private void RenderNumberBubble(ID2D1RenderTarget rt, DrawElement el, DisplayInfo display, double opacity)
    {
        var c = CoordinateMath.NormToPixel(new NormalizedPoint(el.X, el.Y), display);
        var fontPx = ScaleFontSize(el.FontSize, display);
        var r = Math.Max(16f, fontPx * 0.95f);
        using var brush = rt.CreateSolidColorBrush(ParseHexColor(el.Color, (float)opacity));
        var circle = ScreenPenMath.BuildWobblyCircle(c.X, c.Y, r, 36, el.Id.GetHashCode());
        for (var i = 1; i < circle.Count; i++) rt.DrawLine(circle[i - 1], circle[i], brush, 2.6f);
        var digit = string.IsNullOrWhiteSpace(el.Label) ? "1" : el.Label!;
        DrawLabelTextCentered(rt, c.X, c.Y, digit, el.FontSize, el.Color, (float)opacity, display);
    }

    private static (float X, float Y) LabelAnchorPixel(DrawElement el, DisplayInfo display, float ox, float oy)
    {
        switch (el.Kind)
        {
            case DrawElementKind.Box:
            case DrawElementKind.Wash:
            case DrawElementKind.Spotlight:
                var r = CoordinateMath.NormRectToPixel(new NormalizedRect(el.X, el.Y, el.W, el.H), display);
                return ((float)(r.X + ox), (float)(r.Y + r.Height + 8 + oy));
            case DrawElementKind.Arrow:
                var p = CoordinateMath.NormToPixel(new NormalizedPoint(el.ToX, el.ToY), display);
                return ((float)(p.X + ox + 10), (float)(p.Y + oy - 10));
            default:
                var q = CoordinateMath.NormToPixel(new NormalizedPoint(el.X, el.Y), display);
                return ((float)(q.X + ox + 12), (float)(q.Y + oy + 14));
        }
    }

    private static float ScaleFontSize(double fontSize, DisplayInfo display) =>
        (float)Math.Clamp(fontSize * (display.HeightPx / 1080.0), 10, 96);

    private IDWriteTextFormat GetTextFormat(int pixelSize)
    {
        var key = Math.Clamp(pixelSize, 8, 120);
        if (!_textFormats.TryGetValue(key, out var fmt))
        {
            fmt = _dwriteFactory!.CreateTextFormat("Segoe Print", FontWeight.Normal, FontStyle.Normal, FontStretch.Normal, key);
            _textFormats[key] = fmt;
        }
        return fmt;
    }

    private void DrawLabelText(ID2D1RenderTarget rt, float x, float y, string text, double fontSize, string colorHex, float opacity, DisplayInfo display)
    {
        if (_dwriteFactory is null) return;
        var px = ScaleFontSize(fontSize, display);
        var format = GetTextFormat((int)Math.Round(px));
        using var layout = _dwriteFactory.CreateTextLayout(text, format, 4096f, 512f);
        var origin = new Vector2(x, y);
        // Dark underlay for readability over any background, then the ink color on top.
        using var under = rt.CreateSolidColorBrush(new Color4(0.05f, 0.05f, 0.08f, Math.Min(0.85f, opacity)));
        using var ink = rt.CreateSolidColorBrush(ParseHexColor(colorHex, opacity));
        foreach (var (dx, dy) in new[] { (-1.4f, 0f), (1.4f, 0f), (0f, -1.4f), (0f, 1.4f) })
            rt.DrawTextLayout(new Vector2(x + dx, y + dy), layout, under);
        rt.DrawTextLayout(origin, layout, ink);
    }

    private void DrawLabelTextCentered(ID2D1RenderTarget rt, float cx, float cy, string text, double fontSize, string colorHex, float opacity, DisplayInfo display)
    {
        if (_dwriteFactory is null) return;
        var px = ScaleFontSize(fontSize, display);
        var format = GetTextFormat((int)Math.Round(px));
        using var layout = _dwriteFactory.CreateTextLayout(text, format, 512f, 256f);
        var metrics = layout.Metrics;
        var origin = new Vector2(cx - (float)(metrics.Width / 2), cy - (float)(metrics.Height / 2) - px * 0.08f);
        using var under = rt.CreateSolidColorBrush(new Color4(0.05f, 0.05f, 0.08f, Math.Min(0.85f, opacity)));
        using var ink = rt.CreateSolidColorBrush(ParseHexColor(colorHex, opacity));
        foreach (var (dx, dy) in new[] { (-1.2f, 0f), (1.2f, 0f), (0f, -1.2f), (0f, 1.2f) })
            rt.DrawTextLayout(new Vector2(origin.X + dx, origin.Y + dy), layout, under);
        rt.DrawTextLayout(origin, layout, ink);
    }

    private static IReadOnlyList<Vector2> BuildPixelPath(DrawElement el, DisplayInfo display, float ox, float oy)
    {
        switch (el.Kind)
        {
            case DrawElementKind.Box:
            case DrawElementKind.Wash:
                var rect = CoordinateMath.NormRectToPixel(new NormalizedRect(el.X, el.Y, el.W, el.H), display);
                return ScreenPenMath.BuildWobblyRect(rect.X + ox, rect.Y + oy, rect.Width, rect.Height, el.Id.GetHashCode());
            case DrawElementKind.Circle:
            case DrawElementKind.NumberBubble:
                var c = CoordinateMath.NormToPixel(new NormalizedPoint(el.X, el.Y), display);
                var r = (float)((el.Radius / 1000.0) * Math.Min(display.WidthPx, display.HeightPx));
                return ScreenPenMath.BuildWobblyCircle(c.X + ox, c.Y + oy, Math.Max(14f, r), 40, el.Id.GetHashCode());
            case DrawElementKind.Arrow:
                var from = CoordinateMath.NormToPixel(new NormalizedPoint(el.FromX, el.FromY), display);
                var to = CoordinateMath.NormToPixel(new NormalizedPoint(el.ToX, el.ToY), display);
                var (shaft, head) = ScreenPenMath.BuildCurvedArrow(
                    new Vector2(from.X + ox, from.Y + oy),
                    new Vector2(to.X + ox, to.Y + oy));
                return shaft.Concat(head).ToList();
            case DrawElementKind.Underline:
                var u1 = CoordinateMath.NormToPixel(new NormalizedPoint(el.X, el.Y), display);
                var u2x = CoordinateMath.NormToPixel(new NormalizedPoint(el.X + el.W, el.Y + el.H * 0.5), display);
                return ScreenPenMath.BuildWavyUnderline((float)(u1.X + ox), (float)(u1.Y + oy), (float)(u2x.X + ox), (float)(u2x.Y + oy));
            case DrawElementKind.FreehandPath when el.Points is { Count: > 1 }:
                return el.Points.Select(p =>
                {
                    var px = CoordinateMath.NormToPixel(p, display);
                    return new Vector2(px.X + ox, px.Y + oy);
                }).ToList();
            default:
                var pt = CoordinateMath.NormToPixel(new NormalizedPoint(el.X, el.Y), display);
                return ScreenPenMath.BuildWobblyCircle(pt.X + ox, pt.Y + oy, 16f, 24, el.Id.GetHashCode());
        }
    }

    private static Color4 ParseHexColor(string hex, float alpha)
    {
        var clean = (hex ?? "#2563EB").TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return new Color4(r / 255f, g / 255f, b / 255f, Math.Clamp(alpha, 0f, 1f));
        }
        return new Color4(0.145f, 0.388f, 0.922f, Math.Clamp(alpha, 0f, 1f));
    }

    private void OnScrolled(object? sender, ScreenScrollDelta delta) => ApplyScrollDelta(delta);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scrollFollower.Scrolled -= OnScrolled;
        foreach (var f in _textFormats.Values) f.Dispose();
        _textFormats.Clear();
        _dwriteFactory?.Dispose();
        _d2dFactory?.Dispose();
    }
}
