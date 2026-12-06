using Auther.Contracts;
using Auther.Platform;

namespace Auther.Drawing;

/// <summary>
/// Full-desktop overlay canvas state: animated pen strokes, nib pose indicator, synced live
/// captions, scroll-following, and click-target flash rings. Actual pixel rendering lives in
/// the WinUI DrawingOverlayWindow (XAML retained-mode path); this class owns the mark state,
/// animations, and per-display binding.
/// </summary>
public sealed class ScreenDrawingOverlay : IOverlayCanvas
{
    private readonly IScreenCaptureService _capture;
    private readonly IScreenScrollFollower _scrollFollower;
    private readonly DrawingFoleySynthesizer _foley;
    private readonly ScrollFollowController _controller = new();
    private readonly object _stateLock = new();
    private string? _liveCaption;
    private (NormalizedPoint Point, string Button, string? DisplayName, DateTimeOffset ExpiresAt)? _flashTarget;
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
    }

    public string? CurrentLiveCaption => _liveCaption;
    public IReadOnlyList<TrackedOverlayMark> CurrentMarks => _controller.Snapshot();

    /// <summary>Active click-target flash ring (if unexpired), for the XAML overlay to draw.</summary>
    public (NormalizedPoint Point, string Button, string? DisplayName)? CurrentFlash
    {
        get
        {
            lock (_stateLock)
            {
                if (_flashTarget is { } f && f.ExpiresAt > DateTimeOffset.UtcNow)
                    return (f.Point, f.Button, f.DisplayName);
                return null;
            }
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

    public void FlashClickTarget(NormalizedPoint point, string button = "left", DisplayInfo? display = null)
    {
        lock (_stateLock)
        {
            _flashTarget = (NormalizedPoint.Clamped(point.X, point.Y), button, display?.DeviceName, DateTimeOffset.UtcNow.AddMilliseconds(650));
        }
        FrameUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SetLiveCaption(string? caption)
    {
        _liveCaption = caption;
        FrameUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyScrollDelta(ScreenScrollDelta delta)
    {
        var display = _capture.GetActiveDisplay();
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

    private void OnScrolled(object? sender, ScreenScrollDelta delta) => ApplyScrollDelta(delta);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scrollFollower.Scrolled -= OnScrolled;
    }
}
