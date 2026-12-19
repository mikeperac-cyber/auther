using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Auther.Contracts;
using FlaUI.Core;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace Auther.Platform;

/// <summary>
/// Lightweight Win32 foreground inspector and child-control enumerator providing
/// normalized 0–1000 interactive bounds for UIA snapping and guided step verification.
/// </summary>
public sealed class WindowsUiaService : IUiaService, IDisposable
{
    // UIA scans cross the COM boundary per element and cost tens-to-hundreds of ms; tool calls
    // within one agent turn re-request the same foreground window's controls repeatedly.
    private static readonly TimeSpan ControlsTtl = TimeSpan.FromMilliseconds(1500);
    private readonly object _controlsLock = new();
    private nint _controlsHwnd;
    private string _controlsDisplayKey = string.Empty;
    private IReadOnlyList<UiaElementInfo>? _controlsCache;
    private DateTimeOffset _controlsCachedAt = DateTimeOffset.MinValue;
    private int _controlsCapacity;

    // UIA3Automation spins up COM/UIA plumbing per construction; one instance serves all scans.
    private UIA3Automation? _automation;
    private UIA3Automation Automation
    {
        get
        {
            if (_automation is null)
            {
                lock (_controlsLock)
                    _automation ??= new UIA3Automation();
            }
            return _automation;
        }
    }

    /// <summary>Releases the UIA3 COM plumbing this service created. FlaUI elements expose no Dispose in 5.0;
    /// they are plain RCWs and are collected with the automation object.</summary>
    public void Dispose()
    {
        lock (_controlsLock)
        {
            _controlsCache = null;
            _automation?.Dispose();
            _automation = null;
        }
    }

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

        var displayKey = $"{display.DeviceName}:{display.OriginX},{display.OriginY}:{display.WidthPx}x{display.HeightPx}";
        lock (_controlsLock)
        {
            if (_controlsCache is { } cached &&
                _controlsHwnd == fg &&
                _controlsDisplayKey == displayKey &&
                _controlsCapacity >= maxControls &&
                DateTimeOffset.UtcNow - _controlsCachedAt < ControlsTtl)
            {
                return maxControls >= cached.Count ? cached : cached.Take(maxControls).ToList();
            }
        }

        // Real UI Automation first: it sees inside Chrome/Electron/web content where
        // EnumChildWindows only finds a single renderer HWND.
        var uia = TryGetUia3Controls(fg, display, maxControls);
        if (uia is not { Count: > 0 }) uia = GetWin32ChildControls(fg, display, maxControls);


        lock (_controlsLock)
        {
            _controlsHwnd = fg;
            _controlsDisplayKey = displayKey;
            _controlsCache = uia;
            _controlsCachedAt = DateTimeOffset.UtcNow;
            _controlsCapacity = maxControls;
        }
        return uia;
    }

    /// <summary>UIA3 walk of the foreground window's interactive descendants. Returns null on failure
    /// or when nothing usable is found so the caller can fall back to the Win32 child-window scan.
    /// FindAll's condition is applied natively; we only pay COM property reads for matches until
    /// maxControls usable elements are collected.</summary>
    private IReadOnlyList<UiaElementInfo>? TryGetUia3Controls(nint fgHwnd, DisplayInfo display, int maxControls)
    {
        try
        {
            var automation = Automation;
            var root = automation.FromHandle(fgHwnd);
            if (root is null || root.IsOffscreen) return null;

            var cf = automation.ConditionFactory;
            ConditionBase cond = cf.ByControlType(InteractiveControlTypes[0]);
            foreach (var t in InteractiveControlTypes.Skip(1))
                cond = cond.Or(cf.ByControlType(t));

            var found = root.FindAll(TreeScope.Descendants, cond);
            var results = new List<UiaElementInfo>(Math.Min(maxControls, found.Length));
            foreach (var el in found)
            {
                if (results.Count >= maxControls) break;
                if (el.IsOffscreen || !el.IsEnabled) continue;
                var rect = el.BoundingRectangle;
                var w = rect.Width;
                var h = rect.Height;
                if (w < 8 || h < 8) continue;

                var name = el.Name?.Trim() ?? string.Empty;
                var autoId = el.AutomationId ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(autoId)) continue;

                if (!CoordinateMath.TryPixelRectToNormInDisplay(
                        new PixelRect(rect.X, rect.Y, w, h), display, out var normBounds))
                    continue;
                results.Add(new UiaElementInfo(
                    Name: string.IsNullOrWhiteSpace(name) ? autoId : name,
                    ControlType: el.ControlType.ToString(),
                    AutomationId: autoId,
                    Bounds: normBounds,
                    IsEnabled: el.IsEnabled,
                    IsFocusable: true));
            }
            return results;
        }
        catch
        {
            return null;
        }
    }

    private static readonly ControlType[] InteractiveControlTypes =
    [
        ControlType.Button,
        ControlType.Edit,
        ControlType.ComboBox,
        ControlType.CheckBox,
        ControlType.RadioButton,
        ControlType.ListItem,
        ControlType.MenuItem,
        ControlType.TabItem,
        ControlType.Hyperlink,
        ControlType.TreeItem,
        ControlType.Spinner,
        ControlType.Slider,
        ControlType.SplitButton,
        ControlType.DataItem,
        ControlType.List,
        ControlType.Document
    ];

    private static IReadOnlyList<UiaElementInfo> GetWin32ChildControls(nint fg, DisplayInfo display, int maxControls)
    {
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

            if (!CoordinateMath.TryPixelRectToNormInDisplay(
                    new PixelRect(rect.Left, rect.Top, w, h), display, out var normBounds))
                return true;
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
        var uiaValue = TryReadFocusedValueViaUia3();
        if (!string.IsNullOrWhiteSpace(uiaValue)) return uiaValue;

        var fg = GetForegroundWindow();
        if (fg == nint.Zero) return null;
        var threadId = GetWindowThreadProcessId(fg, out _);
        var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        if (!GetGUIThreadInfo(threadId, ref info) || info.hwndFocus == nint.Zero)
            return null;

        // A synchronous SendMessage to a hung window blocks the caller forever; give up after a bounded wait.
        const uint wmGetTextLength = 0x000E, wmGetText = 0x000D, smtoAbortIfHung = 0x0002, timeoutMs = 2000;
        if (SendMessageTimeout(info.hwndFocus, wmGetTextLength, nint.Zero, nint.Zero, smtoAbortIfHung, timeoutMs, out var lenResult) == nint.Zero)
            return null;
        var len = lenResult.ToInt32();
        if (len <= 0 || len > 8192) return null;
        var sb = new StringBuilder(len + 1);
        if (SendMessageTimeout(info.hwndFocus, wmGetText, new nint(sb.Capacity), sb, smtoAbortIfHung, timeoutMs, out _) == nint.Zero)
            return null;
        return sb.ToString();
    }

    /// <summary>UIA ValuePattern on the focused element — works in Chrome/Electron where WM_GETTEXT returns nothing.</summary>
    private string? TryReadFocusedValueViaUia3()
    {
        try
        {
            var focused = Automation.FocusedElement();
            if (focused is null) return null;
            var value = focused.Patterns.Value.PatternOrDefault?.Value.Value;
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch { return null; }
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
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeout(nint hWnd, uint msg, nint wParam, nint lParam, uint fuFlags, uint uTimeout, out nint lpdwResult);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeout(nint hWnd, uint msg, nint wParam, StringBuilder lParam, uint fuFlags, uint uTimeout, out nint lpdwResult);
}
