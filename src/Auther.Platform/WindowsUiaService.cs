using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Auther.Contracts;

namespace Auther.Platform;

/// <summary>
/// Lightweight Win32 foreground inspector and child-control enumerator providing
/// normalized 0–1000 interactive bounds for UIA snapping and guided step verification.
/// </summary>
public sealed class WindowsUiaService : IUiaService
{
    public ForegroundSignature GetForegroundSignature()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == nint.Zero)
            return new ForegroundSignature(nint.Zero, string.Empty, string.Empty, string.Empty);

        var title = ReadWindowText(hwnd);
        var processName = GetProcessName(hwnd);
        var focusedName = ReadFocusedControlName(hwnd);
        return new ForegroundSignature(hwnd, title, processName, focusedName);
    }

    public IReadOnlyList<UiaElementInfo> GetInteractiveControls(DisplayInfo display, int maxControls = 40)
    {
        var fg = GetForegroundWindow();
        if (fg == nint.Zero) return [];

        var results = new List<UiaElementInfo>(maxControls);
        EnumChildWindows(fg, (child, _) =>
        {
            if (results.Count >= maxControls) return false;
            if (!IsWindowVisible(child) || !IsWindowEnabled(child)) return true;
            if (!GetWindowRect(child, out var rect)) return true;

            var w = rect.Right - rect.Left;
            var h = rect.Bottom - rect.Top;
            if (w < 8 || h < 8) return true;

            var name = ReadWindowText(child);
            var cls = ReadClassName(child);
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(cls)) return true;

            var normBounds = CoordinateMath.PixelRectToNorm(new PixelRect(rect.Left, rect.Top, w, h), display);
            results.Add(new UiaElementInfo(
                Name: string.IsNullOrWhiteSpace(name) ? cls : name,
                ControlType: MapClassToControlType(cls),
                AutomationId: cls,
                Bounds: normBounds,
                IsEnabled: true,
                IsFocusable: true));
            return true;
        }, nint.Zero);

        return results;
    }

    public string? ReadFocusedTextValue()
    {
        var fg = GetForegroundWindow();
        if (fg == nint.Zero) return null;
        var threadId = GetWindowThreadProcessId(fg, out _);
        var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        if (!GetGUIThreadInfo(threadId, ref info) || info.hwndFocus == nint.Zero)
            return null;

        var len = SendMessage(info.hwndFocus, 0x000E /* WM_GETTEXTLENGTH */, nint.Zero, nint.Zero).ToInt32();
        if (len <= 0 || len > 8192) return null;
        var sb = new StringBuilder(len + 1);
        SendMessage(info.hwndFocus, 0x000D /* WM_GETTEXT */, new nint(sb.Capacity), sb);
        return sb.ToString();
    }

    private static string ReadFocusedControlName(nint fgHwnd)
    {
        var threadId = GetWindowThreadProcessId(fgHwnd, out _);
        var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        if (!GetGUIThreadInfo(threadId, ref info) || info.hwndFocus == nint.Zero)
            return string.Empty;
        var text = ReadWindowText(info.hwndFocus);
        return string.IsNullOrWhiteSpace(text) ? ReadClassName(info.hwndFocus) : text;
    }

    private static string GetProcessName(nint hwnd)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return string.Empty;
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch { return string.Empty; }
    }

    private static string ReadWindowText(nint hwnd)
    {
        var sb = new StringBuilder(256);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    private static string ReadClassName(nint hwnd)
    {
        var sb = new StringBuilder(128);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    private static string MapClassToControlType(string cls) => cls.ToLowerInvariant() switch
    {
        var c when c.Contains("button") => "Button",
        var c when c.Contains("edit") || c.Contains("richedit") => "Edit",
        var c when c.Contains("combo") => "ComboBox",
        var c when c.Contains("list") => "List",
        var c when c.Contains("tab") => "Tab",
        _ => "Control"
    };

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public uint cbSize;
        public uint flags;
        public nint hwndActive;
        public nint hwndFocus;
        public nint hwndCapture;
        public nint hwndMenuOwner;
        public nint hwndMoveSize;
        public nint hwndCaret;
        public Win32WindowHelper.RECT rcCaret;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint hWndParent, EnumWindowsProc lpEnumFunc, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out Win32WindowHelper.RECT lpRect);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, StringBuilder lParam);
}
