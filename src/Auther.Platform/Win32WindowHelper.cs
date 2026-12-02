using System.Runtime.InteropServices;

namespace Auther.Platform;

/// <summary>Win32 window style, click-through, drag, capture exclusion, and fullscreen guard helpers.</summary>
public static class Win32WindowHelper
{
    private const int GWL_EXSTYLE = -20;
    private const int GWL_STYLE = -16;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_LAYERED = 0x00080000L;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint WM_NCLBUTTONDOWN = 0x00A1;
    private static readonly nint HTCAPTION = new(2);
    private static readonly nint HWND_TOPMOST = new(-1);

    /// <summary>Configures a non-interactive topmost window (cursor, full-screen drawing overlay) that never steals focus.</summary>
    public static void ConfigureNonRudeTopmost(nint hwnd, bool hideFromTaskbar = true)
    {
        if (hwnd == nint.Zero) return;
        var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOPMOST | WS_EX_NOACTIVATE;
        if (hideFromTaskbar) exStyle |= WS_EX_TOOLWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new nint(exStyle));
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    /// <summary>Configures an interactive topmost window (Dynamic Island) that accepts keyboard typing and clicks.</summary>
    public static void ConfigureInteractiveTopmost(nint hwnd, bool hideFromTaskbar = false)
    {
        if (hwnd == nint.Zero) return;
        var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOPMOST;
        exStyle &= ~WS_EX_NOACTIVATE;
        if (hideFromTaskbar) exStyle |= WS_EX_TOOLWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new nint(exStyle));
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    /// <summary>
    /// Enables/disables mouse click-through while explicitly initializing LWA_ALPHA=255 so DirectComposition
    /// stays visible and crystal clear on Windows 10/11.
    /// </summary>
    public static void SetClickThrough(nint hwnd, bool clickThrough)
    {
        if (hwnd == nint.Zero) return;
        var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
        if (clickThrough)
            exStyle |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        else
            exStyle &= ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new nint(exStyle));
        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
    }

    /// <summary>Initiates a native Win32 window drag on a frameless custom titlebar.</summary>
    public static void BeginWindowDrag(nint hwnd)
    {
        if (hwnd == nint.Zero) return;
        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, nint.Zero);
    }

    // ---- WM_NCHITTEST caption-drag subclass ---------------------------------
    // Returns HTCAPTION for the top caption strip so the window drags natively,
    // independent of XAML pointer routing. RightExclusionPx keeps the top-right
    // button zone (badge + close) clickable.

    private const int GWLP_WNDPROC = -4;
    private const uint WM_NCHITTEST = 0x0084;
    private const int WM_NCDESTROY = 0x0082;

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);
    private sealed record SubclassState(nint OldProc, int CaptionHeightPx, int RightExclusionPx);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, SubclassState> _subclasses = new();
    private static readonly WndProcDelegate _wndProc = CustomWndProc;

    /// <summary>Subclass hwnd so its top <paramref name="captionHeightPx"/> strip drags like a caption.</summary>
    public static void EnableCaptionDrag(nint hwnd, int captionHeightPx, int rightExclusionPx = 0)
    {
        if (hwnd == nint.Zero || _subclasses.ContainsKey(hwnd)) return;
        var oldProc = SetWindowLongPtr(hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_wndProc));
        if (oldProc == nint.Zero) return;
        _subclasses[hwnd] = new SubclassState(oldProc, captionHeightPx, rightExclusionPx);
    }

    private static nint CustomWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_NCHITTEST && _subclasses.TryGetValue(hwnd, out var s))
        {
            var lx = unchecked((short)(lParam.ToInt32() & 0xFFFF));
            var ly = unchecked((short)((lParam.ToInt32() >> 16) & 0xFFFF));
            var pt = new POINT { X = lx, Y = ly };
            if (ScreenToClient(hwnd, ref pt) &&
                pt.Y >= 0 && pt.Y < s.CaptionHeightPx &&
                GetClientRect(hwnd, out var rc) &&
                pt.X < rc.Right - s.RightExclusionPx)
            {
                return HTCAPTION;
            }
        }
        else if (msg == WM_NCDESTROY && _subclasses.TryRemove(hwnd, out var dead))
        {
            // Chain destroy so the original proc still tears down cleanly.
            return CallWindowProc(dead.OldProc, hwnd, msg, wParam, lParam);
        }

        return _subclasses.TryGetValue(hwnd, out var st)
            ? CallWindowProc(st.OldProc, hwnd, msg, wParam, lParam)
            : DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public static void SetExcludeFromCapture(nint hwnd, bool exclude)
    {
        if (hwnd == nint.Zero) return;
        SetWindowDisplayAffinity(hwnd, exclude ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
    }

    public static bool IsExclusiveFullscreenActive(nint ownWindowHandle)
    {
        var fg = GetForegroundWindow();
        if (fg == nint.Zero || fg == ownWindowHandle) return false;
        if (!GetWindowRect(fg, out var rect)) return false;

        var monitor = MonitorFromWindow(fg, 2);
        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref mi)) return false;

        var coversMonitor =
            rect.Left <= mi.rcMonitor.Left &&
            rect.Top <= mi.rcMonitor.Top &&
            rect.Right >= mi.rcMonitor.Right &&
            rect.Bottom >= mi.rcMonitor.Bottom;
        if (!coversMonitor) return false;

        var style = GetWindowLongPtr(fg, GWL_STYLE).ToInt64();
        var hasFrame = (style & (WS_CAPTION | WS_THICKFRAME)) != 0;
        return !hasFrame;
    }

    /// <summary>Show/hide a top-level window without activating it (CaptureYield steps Auther's own windows aside).</summary>
    public static void SetWindowVisible(nint hwnd, bool visible)
    {
        if (hwnd == nint.Zero) return;
        ShowWindow(hwnd, visible ? SW_SHOWNOACTIVATE : SW_HIDE);
    }

    public static (int X, int Y) GetCursorScreenPoint() =>
        GetCursorPos(out var pt) ? (pt.X, pt.Y) : (0, 0);

    public static void ActivateWindow(nint hwnd)
    {
        if (hwnd == nint.Zero) return;
        SetForegroundWindow(hwnd);
    }

    /// <summary>Ultra-low-latency non-activating Win32 move for VSync-locked 120Hz cursor tracking.</summary>
    public static void MoveWindowFast(nint hwnd, int x, int y)
    {
        if (hwnd == nint.Zero) return;
        SetWindowPos(hwnd, nint.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | 0x0004 /* SWP_NOZORDER */ | 0x4000 /* SWP_ASYNCWINDOWPOS */);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern nint SendMessage(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern nint CallWindowProc(nint lpPrevWndFunc, nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint hwnd, uint dwAffinity);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int nCmdShow);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint hwnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int nIndex, nint dwNewLong);
}
