using System.Runtime.InteropServices;
using Auther.Platform;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Auther.App.Shell;

/// <summary>
/// True per-pixel transparent WinUI 3 SystemBackdrop powered by Windows.UI.Composition.Compositor
/// (zero-alpha CompositionColorBrush) + CoreMessaging DispatcherQueue.
/// </summary>
public sealed class TransparentSystemBackdrop : SystemBackdrop
{
    private static global::Windows.UI.Composition.Compositor? _systemCompositor;
    private static nint _dispatcherQueueController;
    private global::Windows.UI.Composition.CompositionColorBrush? _transparentBrush;

    private static global::Windows.UI.Composition.Compositor GetSystemCompositor()
    {
        if (_systemCompositor is not null) return _systemCompositor;

        if (global::Windows.System.DispatcherQueue.GetForCurrentThread() is null && _dispatcherQueueController == nint.Zero)
        {
            var opts = new DispatcherQueueOptions
            {
                dwSize = Marshal.SizeOf<DispatcherQueueOptions>(),
                threadType = 2,
                apartmentType = 2
            };
            CreateDispatcherQueueController(opts, out _dispatcherQueueController);
        }

        _systemCompositor = new global::Windows.UI.Composition.Compositor();
        return _systemCompositor;
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        var compositor = GetSystemCompositor();
        _transparentBrush ??= compositor.CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
        connectedTarget.SystemBackdrop = _transparentBrush;
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        disconnectedTarget.SystemBackdrop = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions { public int dwSize, threadType, apartmentType; }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out nint controller);
}

public static class TransparentBackdrop
{
    public static int DipToPx(double dips, double scaleFactor) =>
        (int)Math.Ceiling(dips * Math.Max(1.0, scaleFactor));

    public static void MakeBorderlessTransparent(Window window, bool clickThrough = false)
    {
        window.SystemBackdrop = new TransparentSystemBackdrop();
        var hwnd = WindowNative.GetWindowHandle(window);

        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.SetBorderAndTitleBar(false, false);
        }

        var style = GetWindowLongPtr(hwnd, -16).ToInt64();
        style &= ~(0x00C00000L | 0x00040000L | 0x00800000L); // WS_CAPTION | WS_THICKFRAME | WS_BORDER
        SetWindowLongPtr(hwnd, -16, new nint(style));

        int cornerPref = 1; // DWMWCP_DONOTROUND
        DwmSetWindowAttribute(hwnd, 33, ref cornerPref, sizeof(int));
        uint borderNone = 0xFFFFFFFE; // DWMWA_COLOR_NONE
        DwmSetWindowAttribute(hwnd, 34, ref borderNone, sizeof(uint));

        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);

        if (clickThrough)
            Win32WindowHelper.SetClickThrough(hwnd, true);
        else
            Win32WindowHelper.ConfigureInteractiveTopmost(hwnd, hideFromTaskbar: false);
    }

    /// <summary>
    /// Configures a frameless rounded studio window (Settings, 3D Studio, Work Shelf)
    /// without conflicting ExtendsContentIntoTitleBar caption buttons, and enables native drag on dragRegion.
    /// </summary>
    public static void MakeBorderlessCardWindow(Window window, FrameworkElement? dragRegion = null, bool darkBorder = true)
    {
        window.ExtendsContentIntoTitleBar = false;
        var hwnd = WindowNative.GetWindowHandle(window);
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = true;
            presenter.IsResizable = true;
            presenter.SetBorderAndTitleBar(true, false);
        }

        int cornerPref = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref cornerPref, sizeof(int));
        uint borderColor = darkBorder ? 0x0034342Eu : 0x00C8DCE6u;
        DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(uint));

        if (dragRegion is not null)
        {
            // Poll-based drag: immune to XAML pointer-capture/move delivery quirks.
            // The timer only runs while the left button is held on the drag region.
            var dragTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            dragTimer.Interval = TimeSpan.FromMilliseconds(15);
            PointInt32 dragOffset = default;
            bool dragging = false;

            void StopDrag()
            {
                dragging = false;
                dragTimer.Stop();
            }

            dragTimer.Tick += (_, _) =>
            {
                if (!dragging || !Win32WindowHelper.IsLeftButtonDown())
                {
                    StopDrag();
                    return;
                }
                var (cx, cy) = Win32WindowHelper.GetCursorScreenPoint();
                window.AppWindow.Move(new PointInt32(dragOffset.X + cx, dragOffset.Y + cy));
            };

            dragRegion.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(dragRegion).Properties.IsLeftButtonPressed || dragging)
                    return;
                var (cx, cy) = Win32WindowHelper.GetCursorScreenPoint();
                var pos = window.AppWindow.Position;
                dragOffset = new PointInt32(pos.X - cx, pos.Y - cy);
                dragging = true;
                dragTimer.Start();
            };
            dragRegion.PointerReleased += (_, _) => StopDrag();
            dragRegion.PointerCanceled += (_, _) => StopDrag();
            dragRegion.PointerCaptureLost += (_, _) => StopDrag();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS pMarInset);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref uint attrValue, int attrSize);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int nIndex, nint dwNewLong);
}
