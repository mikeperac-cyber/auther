namespace Auther.Contracts;

public enum DrawElementKind
{
    Pointer,
    Box,
    Arrow,
    Circle,
    FreehandPath,
    Highlight,
    Clear,
    /// <summary>Handwritten-style text label drawn at (X,Y) with DirectWrite.</summary>
    Text,
    /// <summary>Filled highlight rectangle (translucent wash, not a stroke).</summary>
    Wash,
    /// <summary>Wavy hand-drawn underline spanning (X,Y,W).</summary>
    Underline,
    /// <summary>Numbered step badge: wobbly circle + digit label at (X,Y).</summary>
    NumberBubble,
    /// <summary>Spotlight: dims the whole display except the rect (X,Y,W,H).</summary>
    Spotlight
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
    /// <summary>Font size in pixels (scaled by display); used by Text and NumberBubble.</summary>
    public double FontSize { get; init; } = 22;
    /// <summary>HeyClicky-style pacing cue spoken while this mark draws (draw_program steps).</summary>
    public string? Say { get; init; }
    public bool FollowScroll { get; init; } = true;
    /// <summary>DeviceName of the display this mark belongs to (null = active display at creation).</summary>
    public string? DisplayName { get; init; }
    /// <summary>Board marks go to the grid-paper board window (0–1000 across its canvas), not a display.</summary>
    public DrawSurface Surface { get; init; } = DrawSurface.Screen;
}

public enum DrawSurface { Screen, Board }

/// <summary>One step of a speech-paced drawing program: optional narration + marks.</summary>
public sealed record DrawProgramStep(
    string? Say,
    string? Caption,
    IReadOnlyList<DrawElement> Elements,
    int DelayMs = 0);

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

/// <summary>A left-button release anywhere on the desktop, in physical virtual-screen pixels.</summary>
public readonly record struct ScreenClick(int X, int Y, DateTimeOffset At);

public interface IScreenScrollFollower : IDisposable
{
    event EventHandler<ScreenScrollDelta>? Scrolled;
    event EventHandler<ScreenClick>? Clicked;
    void Start();
    void Stop();
}

public interface IOverlayCanvas : IDisposable
{
    void ShowElements(IReadOnlyList<DrawElement> elements, string? liveCaption = null);
    /// <summary>Append marks without clearing existing ink (speech-paced drawing programs).</summary>
    void AppendElements(IReadOnlyList<DrawElement> elements, string? liveCaption = null);
    void Clear();
    void FlashClickTarget(NormalizedPoint point, string button = "left", DisplayInfo? display = null);
    void SetLiveCaption(string? caption);
    void ApplyScrollDelta(ScreenScrollDelta delta);
}
