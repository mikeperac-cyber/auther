namespace Auther.Contracts;

public enum DrawElementKind
{
    Pointer,
    Box,
    Arrow,
    Circle,
    FreehandPath,
    Highlight,
    Clear
}

public sealed record DrawElement
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public required DrawElementKind Kind { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; }
    public double H { get; init; }
    public double FromX { get; init; }
    public double FromY { get; init; }
    public double ToX { get; init; }
    public double ToY { get; init; }
    public double Radius { get; init; } = 28;
    public IReadOnlyList<NormalizedPoint>? Points { get; init; }
    public string? Label { get; init; }
    public string Color { get; init; } = "#2563EB";
    public double StrokeWidth { get; init; } = 3.2;
    public bool FollowScroll { get; init; } = true;
}

public readonly record struct PenPose(
    double ScreenX,
    double ScreenY,
    double AngleRadians,
    bool IsDown,
    double Pressure);

public sealed record DrawingCaptionCue(
    TimeSpan StartOffset,
    TimeSpan Duration,
    string Text);

public sealed record LessonPlaybackFrame(
    TimeSpan Timestamp,
    IReadOnlyList<DrawElement> Elements,
    string? Caption,
    string? SpokenText);

public sealed record LessonPlaybackScript(
    string Title,
    string Topic,
    IReadOnlyList<LessonPlaybackFrame> Frames);

public readonly record struct ScreenScrollDelta(
    nint WindowHandle,
    double DeltaX,
    double DeltaY,
    DateTimeOffset Timestamp);

public interface IScreenScrollFollower : IDisposable
{
    event EventHandler<ScreenScrollDelta>? Scrolled;
    void Start();
    void Stop();
}

public interface IOverlayCanvas : IDisposable
{
    void ShowElements(IReadOnlyList<DrawElement> elements, string? liveCaption = null);
    void Clear();
    void FlashClickTarget(NormalizedPoint point, string button = "left");
    void SetInteractiveRects(IReadOnlyList<PixelRect> rects);
    void SetLiveCaption(string? caption);
    void ApplyScrollDelta(ScreenScrollDelta delta);
}
