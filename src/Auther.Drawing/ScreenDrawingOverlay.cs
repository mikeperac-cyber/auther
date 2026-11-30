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

    /// <summary>Renders active animated marks onto a Direct2D render target.</summary>
    public void RenderToTarget(ID2D1RenderTarget rt, DisplayInfo display)
    {
        rt.BeginDraw();
        rt.Clear(new Color4(0, 0, 0, 0));

        foreach (var mark in _controller.Snapshot())
        {
            var el = mark.Element;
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
        }

        if (_flashTarget is { } flash)
        {
            var px = CoordinateMath.NormToPixel(flash.Point, display);
            using var ringBrush = rt.CreateSolidColorBrush(new Color4(0.15f, 0.45f, 0.98f, 0.85f));
            rt.DrawEllipse(new Ellipse(new Vector2(px.X, px.Y), 18f, 18f), ringBrush, 3f);
        }

        rt.EndDraw();
    }

    private static IReadOnlyList<Vector2> BuildPixelPath(DrawElement el, DisplayInfo display, float ox, float oy)
    {
        switch (el.Kind)
        {
            case DrawElementKind.Box:
                var rect = CoordinateMath.NormRectToPixel(new NormalizedRect(el.X, el.Y, el.W, el.H), display);
                return ScreenPenMath.BuildWobblyRect(rect.X + ox, rect.Y + oy, rect.Width, rect.Height, el.Id.GetHashCode());
            case DrawElementKind.Circle:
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
        _dwriteFactory?.Dispose();
        _d2dFactory?.Dispose();
    }
}
