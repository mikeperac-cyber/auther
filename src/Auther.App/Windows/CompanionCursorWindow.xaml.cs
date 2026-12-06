using System.Diagnostics;
using Auther.App.Shell;
using Auther.Contracts;
using Auther.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Auther.App.Windows;

/// <summary>
/// VSync-locked (60/120/144Hz via CompositionTarget.Rendering) critically-damped spring
/// companion cursor agent using zero-overhead Win32 MoveWindowFast and live speaking/acting feedback.
/// </summary>
public sealed partial class CompanionCursorWindow : Window
{
    private readonly App _app;
    private readonly nint _hwnd;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastTimeSec;
    private double _posX = 400;
    private double _posY = 300;
    private double _velX;
    private double _velY;
    private int _lastPixelX = int.MinValue;
    private int _lastPixelY = int.MinValue;
    private double? _overrideTargetX;
    private double? _overrideTargetY;
    private DateTimeOffset _overrideUntil = DateTimeOffset.MinValue;
    private bool _hidden;
    private bool _isSpeaking;

    public string ActiveHexColor { get; private set; } = "#FF3B30";

    public CompanionCursorWindow(App app)
    {
        _app = app;
        InitializeComponent();

        TransparentBackdrop.MakeBorderlessTransparent(this, clickThrough: true);
        _hwnd = WindowNative.GetWindowHandle(this);

        var (mx, my) = Win32WindowHelper.GetCursorScreenPoint();
        _posX = mx + 20;
        _posY = my + 18;

        var displays = _app.Capture.GetDisplays();
        var display = displays.FirstOrDefault(d => d.ContainsPixel((int)mx, (int)my))
            ?? _app.Capture.GetPrimaryDisplay();
        var w = TransparentBackdrop.DipToPx(248, display.ScaleFactor);
        var h = TransparentBackdrop.DipToPx(50, display.ScaleFactor);
        AppWindow.MoveAndResize(new RectInt32((int)_posX, (int)_posY, w, h));

        _app.OneBrain.PhaseChanged += (_, phase) => DispatcherQueue.TryEnqueue(() => OnPhaseChanged(phase));
        _app.Audio.SpeakingStateChanged += (_, speaking) => DispatcherQueue.TryEnqueue(() => OnSpeakingChanged(speaking));
        _app.OneBrain.ToolExecuted += (_, res) => DispatcherQueue.TryEnqueue(() =>
        {
            ShowTransientBadge(res.Success ? $"Done: {res.ToolName}" : res.Output, 1600);
        });

        _lastTimeSec = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnRenderFrame;
        Closed += (_, _) => CompositionTarget.Rendering -= OnRenderFrame;
    }

    public void SetCursorColor(string hexColor)
    {
        ActiveHexColor = hexColor;
        var col = ParseHex(hexColor);
        var bright = Color.FromArgb(255,
            (byte)Math.Min(255, col.R + 48),
            (byte)Math.Min(255, col.G + 48),
            (byte)Math.Min(255, col.B + 48));
        var deep = Color.FromArgb(255,
            (byte)(col.R * 0.80),
            (byte)(col.G * 0.80),
            (byte)(col.B * 0.80));

        ArrowTopStop.Color = bright;
        ArrowMidStop.Color = col;
        ArrowBotStop.Color = deep;
        GlowInner.Color = Color.FromArgb(88, col.R, col.G, col.B);
        GlowMid.Color = Color.FromArgb(30, col.R, col.G, col.B);
        GlowOuter.Color = Color.FromArgb(0, col.R, col.G, col.B);
        ActionRipple.Stroke = new SolidColorBrush(Color.FromArgb(170, col.R, col.G, col.B));
        Ghost1Brush.Color = Color.FromArgb(102, col.R, col.G, col.B);
        Ghost2Brush.Color = Color.FromArgb(68, col.R, col.G, col.B);
    }

    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
        if (hidden) AppWindow.Hide();
        else AppWindow.Show(false);
    }

    public void FlyToNormalizedTarget(NormalizedPoint target, string label, int holdMs = 1500, DisplayInfo? display = null)
    {
        var px = CoordinateMath.NormToPixel(target, display ?? _app.Capture.GetActiveDisplay());
        _overrideTargetX = px.X - 18;
        _overrideTargetY = px.Y - 18;
        _overrideUntil = DateTimeOffset.UtcNow.AddMilliseconds(holdMs);
        ActionRipple.Visibility = Visibility.Visible;
        ShowTransientBadge(label, holdMs);
    }

    public void TrackScreenPixel(double pixelX, double pixelY, string label = "Drawing…")
    {
        _overrideTargetX = pixelX - 14;
        _overrideTargetY = pixelY - 14;
        _overrideUntil = DateTimeOffset.UtcNow.AddMilliseconds(420);
        ActionRipple.Visibility = Visibility.Visible;
        ActionLabel.Text = label;
        ActionBadge.Visibility = Visibility.Visible;
    }

    private void OnSpeakingChanged(bool speaking)
    {
        _isSpeaking = speaking;
        if (speaking)
        {
            ActionRipple.Visibility = Visibility.Visible;
            ShowTransientBadge("Speaking…", 12000);
        }
        else if (ActionLabel.Text == "Speaking…")
        {
            ActionBadge.Visibility = Visibility.Collapsed;
            ActionRipple.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPhaseChanged(NotchActivityPhase phase)
    {
        switch (phase)
        {
            case NotchActivityPhase.Thinking: ShowTransientBadge("Thinking…", 10000); break;
            case NotchActivityPhase.Listening: ShowTransientBadge("Listening…", 10000); break;
            case NotchActivityPhase.Dictating: ShowTransientBadge("Dictating…", 10000); break;
            case NotchActivityPhase.Speaking: ShowTransientBadge("Speaking…", 10000); break;
            case NotchActivityPhase.Drawing: ShowTransientBadge("Drawing…", 3500); break;
            case NotchActivityPhase.AgentWorking: ShowTransientBadge("Agent acting…", 6000); break;
            default:
                if (!_isSpeaking)
                {
                    ActionBadge.Visibility = Visibility.Collapsed;
                    ActionRipple.Visibility = Visibility.Collapsed;
                }
                break;
        }
    }

    private void ShowTransientBadge(string text, int durationMs)
    {
        ActionLabel.Text = text.Length > 28 ? text[..28] + "…" : text;
        ActionBadge.Visibility = Visibility.Visible;
        _overrideUntil = DateTimeOffset.UtcNow.AddMilliseconds(durationMs);
    }

    private void OnRenderFrame(object? sender, object e)
    {
        if (_hidden) return;

        var nowSec = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(nowSec - _lastTimeSec, 0.001, 0.05);
        _lastTimeSec = nowSec;

        var nowUtc = DateTimeOffset.UtcNow;
        double targetX, targetY;
        var hasOverride = false;
        if (_overrideTargetX is { } ox && _overrideTargetY is { } oy && nowUtc < _overrideUntil)
        {
            hasOverride = true;
            targetX = ox;
            targetY = oy;
        }
        else
        {
            _overrideTargetX = null;
            _overrideTargetY = null;
            if (!_isSpeaking && nowUtc >= _overrideUntil)
            {
                ActionRipple.Visibility = Visibility.Collapsed;
                if (ActionBadge.Visibility == Visibility.Visible)
                    ActionBadge.Visibility = Visibility.Collapsed;
            }

            var (mx, my) = Win32WindowHelper.GetCursorScreenPoint();
            targetX = mx + 20;
            targetY = my + 18;
        }

        // Critically-damped spring: crisp, silky smooth at 60Hz/120Hz/144Hz with zero overshoot
        const double omega = 22.0; // natural frequency (rad/s)
        var f = 1.0 + 2.0 * dt * omega;
        var oo = omega * omega;
        var hoo = dt * oo;
        var hhoo = dt * hoo;
        var detInv = 1.0 / (f + hhoo);

        var nextX = (f * _posX + dt * _velX + hhoo * targetX) * detInv;
        var nextY = (f * _posY + dt * _velY + hhoo * targetY) * detInv;
        _velX = (_velX + hoo * (targetX - _posX)) * detInv;
        _velY = (_velY + hoo * (targetY - _posY)) * detInv;
        _posX = nextX;
        _posY = nextY;

        var px = (int)Math.Round(_posX);
        var py = (int)Math.Round(_posY);
        if (px != _lastPixelX || py != _lastPixelY)
        {
            _lastPixelX = px;
            _lastPixelY = py;
            Win32WindowHelper.MoveWindowFast(_hwnd, px, py);
        }

        // Velocity-reactive motion: comet ghosts trail opposite travel, arrow stretches with speed.
        var speed = Math.Sqrt(_velX * _velX + _velY * _velY);
        var speedNorm = Math.Clamp(speed / 3200.0, 0.0, 1.0);
        var gx = -_velX * 0.014;
        var gy = -_velY * 0.014;
        Ghost1Offset.X = (float)(gx * 0.55); Ghost1Offset.Y = (float)(gy * 0.55);
        Ghost2Offset.X = (float)(gx * 1.1); Ghost2Offset.Y = (float)(gy * 1.1);
        GhostArrow1.Opacity = speedNorm * 0.55;
        GhostArrow2.Opacity = speedNorm * 0.30;
        var stretch = 1.0 + speedNorm * 0.30;
        ArrowStretch.ScaleX = stretch;
        ArrowStretch.ScaleY = 2.0 - stretch;

        // Idle personality: gentle breathing bob when parked, plus a soft glow pulse.
        if (!hasOverride && !_isSpeaking && speedNorm < 0.04)
            IdleBob.Y = (float)(Math.Sin(nowSec * 1.7) * 1.6);
        else
            IdleBob.Y = 0;

        // Subtle organic breathing glow while speaking or acting
        if (_isSpeaking || hasOverride)
        {
            var pulse = 0.55 + 0.45 * Math.Sin(nowSec * 8.0);
            ActionRipple.Opacity = pulse;
        }
        else
        {
            ActionRipple.Opacity = 0;
        }
    }

    private static Color ParseHex(string hex)
    {
        var clean = (hex ?? "#FF3B30").TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return Color.FromArgb(255, r, g, b);
        }
        return Color.FromArgb(255, 255, 59, 48);
    }
}
