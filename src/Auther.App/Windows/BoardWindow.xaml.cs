using System.Diagnostics;
using Auther.App.Shell;
using Auther.Contracts;
using Auther.Drawing;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Auther.App.Windows;

/// <summary>Grid-paper window that draw_program "board" marks are drawn on, 0–1000 across its canvas.</summary>
public sealed partial class BoardWindow : Window
{
    private readonly App _app;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastTimeSec;
    private bool _animating;

    public ScreenDrawingOverlay Board { get; }
    public bool IsOpen { get; private set; } = true;

    public BoardWindow(App app, string title)
    {
        _app = app;
        InitializeComponent();
        BoardTitleText.Text = title;
        Title = $"Auther Board · {title}";
        Board = new ScreenDrawingOverlay(app.Capture, new NullScrollFollower(), app.Foley);

        TransparentBackdrop.MakeBorderlessCardWindow(this, TitleBarRegion, darkBorder: false);
        var display = _app.Capture.GetActiveDisplay();
        var w = TransparentBackdrop.DipToPx(720, display.ScaleFactor);
        var h = TransparentBackdrop.DipToPx(480, display.ScaleFactor);
        AppWindow.MoveAndResize(new RectInt32(display.OriginX + 48, display.OriginY + 96, w, h));
        if (AppWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = true;

        Board.FrameUpdated += (_, _) => DispatcherQueue.TryEnqueue(() => { _animating = true; Render(); });
        _lastTimeSec = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnRenderFrame;
        Closed += (_, _) =>
        {
            IsOpen = false;
            CompositionTarget.Rendering -= OnRenderFrame;
            Board.Dispose();
        };
    }

    private void OnRenderFrame(object? sender, object e)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _lastTimeSec, 0.001, 0.05);
        _lastTimeSec = now;
        if (!_animating) return;
        Board.Tick(dt);
        _animating = Board.CurrentMarks.Any(m => m.Progress < 1.0);
    }

    private void Render()
    {
        var w = BoardCanvas.ActualWidth;
        var h = BoardCanvas.ActualHeight;
        BoardCanvas.Children.Clear();
        MarkRenderer.Render(BoardCanvas, Board.CurrentMarks, _ => (0, 0, w, h), minTextRefDip: 1080);
        var caption = Board.CurrentLiveCaption;
        CaptionText.Text = caption ?? string.Empty;
        CaptionStrip.Visibility = string.IsNullOrWhiteSpace(caption) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPaperSizeChanged(object sender, SizeChangedEventArgs e)
    {
        DotGridHelper.Render(GridCanvas, e.NewSize.Width, e.NewSize.Height);
        Render();
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

    /// <summary>Board marks never follow page scrolling.</summary>
    private sealed class NullScrollFollower : IScreenScrollFollower
    {
        public event EventHandler<ScreenScrollDelta>? Scrolled { add { } remove { } }
        public event EventHandler<ScreenClick>? Clicked { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }
}
