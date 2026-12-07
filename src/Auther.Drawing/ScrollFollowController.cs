using Auther.Contracts;

namespace Auther.Drawing;

public sealed class TrackedOverlayMark
{
    public required DrawElement Element { get; init; }
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public double Opacity { get; set; } = 1.0;
    public double Progress { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Tracks scroll-following translations for active overlay marks and smoothly fades
/// marks that scroll outside the visible display viewport.
/// </summary>
public sealed class ScrollFollowController
{
    private readonly List<TrackedOverlayMark> _marks = new();
    private readonly object _gate = new();

    public IReadOnlyList<TrackedOverlayMark> Snapshot()
    {
        lock (_gate) return _marks.ToList();
    }

    public void SetMarks(IEnumerable<DrawElement> elements)
    {
        lock (_gate)
        {
            _marks.Clear();
            foreach (var el in elements)
            {
                if (el.Kind == DrawElementKind.Clear)
                {
                    _marks.Clear();
                    continue;
                }
                _marks.Add(new TrackedOverlayMark { Element = el, Progress = 0.0, Opacity = 1.0 });
            }
        }
    }

    /// <summary>Adds marks on top of existing ink without resetting their animation progress.</summary>
    public void AppendMarks(IEnumerable<DrawElement> elements)
    {
        lock (_gate)
        {
            foreach (var el in elements)
            {
                if (el.Kind == DrawElementKind.Clear) continue;
                _marks.Add(new TrackedOverlayMark { Element = el, Progress = 0.0, Opacity = 1.0 });
            }
        }
    }

    public void Clear()
    {
        lock (_gate) _marks.Clear();
    }

    public void AdvanceAnimations(double deltaSeconds, double strokeDurationSec = 0.42)
    {
        var step = deltaSeconds / Math.Max(0.05, strokeDurationSec);
        lock (_gate)
        {
            foreach (var mark in _marks)
            {
                if (mark.Progress < 1.0)
                    mark.Progress = Math.Min(1.0, mark.Progress + step);
            }
        }
    }

    public void ApplyScrollDelta(ScreenScrollDelta delta, DisplayInfo display)
    {
        lock (_gate)
        {
            for (var i = _marks.Count - 1; i >= 0; i--)
            {
                var mark = _marks[i];
                if (!mark.Element.FollowScroll) continue;

                // Only shift marks bound to the display that actually scrolled.
                if (!string.IsNullOrEmpty(mark.Element.DisplayName) &&
                    !string.Equals(mark.Element.DisplayName, display.DeviceName, StringComparison.OrdinalIgnoreCase))
                    continue;

                mark.OffsetX += delta.DeltaX;
                mark.OffsetY += delta.DeltaY;

                var anchorPx = CoordinateMath.NormToPixel(
                    new NormalizedPoint(
                        mark.Element.Kind == DrawElementKind.Arrow ? mark.Element.ToX : mark.Element.X,
                        mark.Element.Kind == DrawElementKind.Arrow ? mark.Element.ToY : mark.Element.Y),
                    display);

                var currentY = anchorPx.Y + mark.OffsetY;
                var margin = 48.0;
                if (currentY < display.OriginY - margin || currentY > display.OriginY + display.HeightPx + margin)
                {
                    mark.Opacity = Math.Max(0.0, mark.Opacity - 0.35);
                    if (mark.Opacity <= 0.01)
                        _marks.RemoveAt(i);
                }
            }
        }
    }
}
