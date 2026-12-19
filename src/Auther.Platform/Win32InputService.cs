using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Auther.Contracts;

namespace Auther.Platform;

/// <summary>Native Win32 mouse, keyboard, drag-and-drop, and app/window switching via SendInput.</summary>
public sealed class Win32InputService : IInputService
{
    public NormalizedPoint GetCursorNormalized(DisplayInfo display)
    {
        var (x, y) = Win32WindowHelper.GetCursorScreenPoint();
        return CoordinateMath.PixelToNorm(x, y, display);
    }

    public void ClickAt(NormalizedPoint norm, DisplayInfo display, string button = "left")
    {
        var pt = CoordinateMath.NormToPixel(norm, display);
        if (!SetCursorPos(pt.X, pt.Y))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetCursorPos failed before click delivery.");
        Thread.Sleep(15);

        switch (button.ToLowerInvariant())
        {
            case "right":
                SendMouseClick(MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP);
                break;
            case "double":
                SendMouseClick(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP);
                Thread.Sleep(55);
                SendMouseClick(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP);
                break;
            default:
                SendMouseClick(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP);
                break;
        }
    }

    public void DragAndDrop(NormalizedPoint from, NormalizedPoint to, DisplayInfo display)
    {
        var p0 = CoordinateMath.NormToPixel(from, display);
        var p1 = CoordinateMath.NormToPixel(to, display);
        if (!SetCursorPos(p0.X, p0.Y))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetCursorPos failed before drag.");
        Thread.Sleep(25);
        var down = new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTDOWN } } };
        if (SendInput(1, [down], Marshal.SizeOf<INPUT>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SendInput rejected the drag's button press.");
        const int steps = 12;
        for (var i = 1; i <= steps; i++)
        {
            var t = i / (double)steps;
            var ix = (int)Math.Round(p0.X + (p1.X - p0.X) * t);
            var iy = (int)Math.Round(p0.Y + (p1.Y - p0.Y) * t);
            SetCursorPos(ix, iy);
            Thread.Sleep(8);
        }
        if (!SendMouseReleaseOnly(MOUSEEVENTF_LEFTUP))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SendInput rejected the drag's button release.");
    }

    public void TypeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var inputs = new List<INPUT>(text.Length * 2);
        foreach (var ch in text)
        {
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE } }
            });
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } }
            });
        }
        var arr = inputs.ToArray();
        var inserted = SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
        EnsureKeyboardInserted(inserted, (uint)arr.Length, [], SendKeyReleaseOnly, Marshal.GetLastWin32Error());
    }

    public void SendHotkeys(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0) return;
        // Unknown names must fail loudly (the executor pre-validates); silently dropping one would send a
        // different chord than requested, e.g. Ctrl alone for ["ctrl", "bogus"].
        var vks = new List<ushort>(keys.Count);
        foreach (var key in keys)
        {
            var vk = MapKeyToVk(key);
            if (vk == 0) throw new ArgumentException($"Unknown hotkey key name '{key}'.", nameof(keys));
            vks.Add(vk);
        }

        var inputs = new List<INPUT>(vks.Count * 2);
        foreach (var vk in vks)
            inputs.Add(KeyInput(vk, false));
        for (var i = vks.Count - 1; i >= 0; i--)
            inputs.Add(KeyInput(vks[i], true));

        var arr = inputs.ToArray();
        var inserted = SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
        EnsureKeyboardInserted(inserted, (uint)arr.Length, vks, SendKeyReleaseOnly, Marshal.GetLastWin32Error());
    }

    public void Scroll(DisplayInfo display, NormalizedPoint? hoverAt, string direction, int notches)
    {
        if (hoverAt is { } at)
        {
            var pt = CoordinateMath.NormToPixel(at, display);
            SetCursorPos(pt.X, pt.Y);
            Thread.Sleep(20);
        }

        // Windows wheel delta: positive scrolls up (content moves down), negative scrolls down.
        var magnitude = Math.Clamp(notches, 1, 50) * 120;
        var delta = direction.Equals("up", StringComparison.OrdinalIgnoreCase) ? magnitude : -magnitude;
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new InputUnion { mi = new MOUSEINPUT { mouseData = (uint)delta, dwFlags = MOUSEEVENTF_WHEEL } }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    public bool OpenOrFocusApp(string appName, IReadOnlyList<string>? args = null)
    {
        if (string.IsNullOrWhiteSpace(appName)) return false;

        // First try focusing an existing matching window
        if (FocusWindowByTitle(appName)) return true;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = appName,
                UseShellExecute = true
            };
            // ArgumentList quotes each argument (paths with spaces) instead of concatenating them raw.
            if (args is { Count: > 0 })
                foreach (var arg in args) psi.ArgumentList.Add(arg);
            using var proc = Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool SwitchWindow(string mode, string? target = null)
    {
        return mode.ToLowerInvariant() switch
        {
            "virtual_desktop_next" => ExecuteChord(["ctrl", "win", "right"]),
            "virtual_desktop_prev" => ExecuteChord(["ctrl", "win", "left"]),
            "move_monitor" => ExecuteChord(["shift", "win", "right"]),
            "focus_window" when !string.IsNullOrWhiteSpace(target) => FocusWindowByTitle(target),
            _ => false
        };
    }

    private bool ExecuteChord(IReadOnlyList<string> keys)
    {
        SendHotkeys(keys);
        return true;
    }

    private static bool FocusWindowByTitle(string query)
    {
        nint matched = nint.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var sb = new StringBuilder(256);
            GetWindowText(hwnd, sb, sb.Capacity);
            var title = sb.ToString();
            if (!string.IsNullOrWhiteSpace(title) && title.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                matched = hwnd;
                return false;
            }
            return true;
        }, nint.Zero);

        if (matched == nint.Zero) return false;
        ShowWindow(matched, 9 /* SW_RESTORE */);
        return SetForegroundWindow(matched);
    }

    private static void SendMouseClick(uint downFlag, uint upFlag)
    {
        var inputs = new[]
        {
            new INPUT
            {
                type = INPUT_MOUSE,
                u = new InputUnion { mi = new MOUSEINPUT { dwFlags = downFlag } }
            },
            new INPUT
            {
                type = INPUT_MOUSE,
                u = new InputUnion { mi = new MOUSEINPUT { dwFlags = upFlag } }
            }
        };
        var inserted = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        EnsureClickPairInserted(inserted, (uint)inputs.Length, upFlag, SendMouseReleaseOnly,
            Marshal.GetLastWin32Error());
    }

    internal static void EnsureClickPairInserted(
        uint inserted,
        uint requested,
        uint releaseFlag,
        Func<uint, bool> releaseOnly,
        int nativeError)
    {
        if (inserted == requested) return;

        // SendInput can insert the down event but reject the up event. Best-effort release only
        // that button; never replay the click pair because its first event may already have acted.
        if (requested == 2 && inserted == 1)
        {
            try { releaseOnly(releaseFlag); }
            catch { /* Preserve the original partial-delivery failure. */ }
        }

        throw new Win32Exception(nativeError,
            $"SendInput inserted {inserted} of {requested} mouse events; the click was not retried.");
    }

    internal static void EnsureKeyboardInserted(
        uint inserted, uint requested, IReadOnlyList<ushort> heldVks, Func<ushort, bool> releaseKey, int nativeError)
    {
        if (inserted == requested) return;

        // A partly inserted chord can leave modifiers down; release them, never replay the input.
        foreach (var vk in heldVks)
        {
            try { releaseKey(vk); }
            catch { /* keep the original failure */ }
        }
        throw new Win32Exception(nativeError,
            $"SendInput inserted {inserted} of {requested} keyboard events; input was not retried.");
    }

    private static bool SendKeyReleaseOnly(ushort vk) =>
        SendInput(1, [KeyInput(vk, true)], Marshal.SizeOf<INPUT>()) == 1;

    private static bool SendMouseReleaseOnly(uint releaseFlag)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new InputUnion { mi = new MOUSEINPUT { dwFlags = releaseFlag } }
        };
        return SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 1;
    }

    private static INPUT KeyInput(ushort vk, bool keyUp) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = keyUp ? KEYEVENTF_KEYUP : 0 } }
    };

    public static ushort MapKeyToVk(string key) => key.Trim().ToLowerInvariant() switch
    {
        "ctrl" or "control" => 0x11,
        "alt" or "menu" => 0x12,
        "shift" => 0x10,
        "win" or "meta" or "cmd" => 0x5B,
        "enter" or "return" => 0x0D,
        "tab" => 0x09,
        "esc" or "escape" => 0x1B,
        "space" => 0x20,
        "backspace" => 0x08,
        "delete" or "del" => 0x2E,
        "left" => 0x25,
        "up" => 0x26,
        "right" => 0x27,
        "down" => 0x28,
        "home" => 0x24,
        "end" => 0x23,
        "pageup" or "pgup" => 0x21,
        "pagedown" or "pgdn" => 0x22,
        "insert" or "ins" => 0x2D,
        var f when f.Length is 2 or 3 && f[0] == 'f' && int.TryParse(f[1..], out var n) && n is >= 1 and <= 24 => (ushort)(0x6F + n),
        var s when s.Length == 1 && char.IsLetterOrDigit(s[0]) => char.ToUpperInvariant(s[0]),
        _ => 0
    };

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public nint dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
}
