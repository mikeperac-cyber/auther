using System.Diagnostics;
using System.Runtime.InteropServices;
using Auther.Contracts;

namespace Auther.Platform;

/// <summary>
/// Low-level Win32 mouse-wheel hook emitting scroll deltas so drawn overlay marks follow scrolled pages.
/// </summary>
public sealed class WindowsScrollFollower : IScreenScrollFollower
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_MOUSEHWHEEL = 0x020E;
    private const int WM_LBUTTONUP = 0x0202;

    private nint _hookId;
    private LowLevelMouseProc? _proc;

    public event EventHandler<ScreenScrollDelta>? Scrolled;
    public event EventHandler<ScreenClick>? Clicked;

    public void Start()
    {
        if (_hookId != nint.Zero) return;
        _proc = HookCallback;
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        var moduleHandle = curModule is not null ? GetModuleHandle(curModule.ModuleName) : nint.Zero;
        _hookId = SetWindowsHookEx(WH_MOUSE_LL, _proc, moduleHandle, 0);
    }

    public void Stop()
    {
        if (_hookId != nint.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = nint.Zero;
        }
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            if (msg == WM_LBUTTONUP && Clicked is { } clicked)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                clicked(this, new ScreenClick(info.pt.X, info.pt.Y, DateTimeOffset.UtcNow));
            }
            else if (msg is WM_MOUSEWHEEL or WM_MOUSEHWHEEL)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                var wheelDelta = (short)((info.mouseData >> 16) & 0xFFFF);
                // Convert standard 120-unit wheel notch to ~48px scroll step
                var pxDelta = (wheelDelta / 120.0) * 48.0;
                var fg = GetForegroundWindow();
                var delta = msg == WM_MOUSEWHEEL
                    ? new ScreenScrollDelta(fg, 0, pxDelta, DateTimeOffset.UtcNow)
                    : new ScreenScrollDelta(fg, pxDelta, 0, DateTimeOffset.UtcNow);
                Scrolled?.Invoke(this, delta);
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose() => Stop();

    private delegate nint LowLevelMouseProc(int nCode, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public Win32WindowHelper.POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public nint dwExtraInfo;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(nint hhk);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint GetModuleHandle(string? lpModuleName);
}
