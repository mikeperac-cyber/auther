using System.Diagnostics;
using System.Runtime.InteropServices;
using Auther.Contracts;

namespace Auther.Platform;

/// <summary>
/// Low-level Win32 mouse-wheel hook emitting scroll deltas so drawn overlay marks follow scrolled pages.
/// The hook lives on a dedicated message-pump thread (as GlobalHotkeyService does): WH_MOUSE_LL callbacks
/// are dispatched by the installing thread, and Windows silently removes the hook whenever that thread
/// misses LowLevelHooksTimeout — which the busy UI thread regularly did. A lost hook is re-installed.
/// </summary>
public sealed class WindowsScrollFollower : IScreenScrollFollower
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_MOUSEHWHEEL = 0x020E;
    private const int WM_LBUTTONUP = 0x0202;
    private const uint WM_QUIT = 0x0012;
    /// <summary>Thread message asking the pump to install a fresh hook.</summary>
    private const uint WM_APP_REHOOK = 0x8000 + 1;
    /// <summary>A callback that ran this long exceeded the LowLevelHooksTimeout budget, so the hook is already gone.</summary>
    private static readonly TimeSpan SlowCallback = TimeSpan.FromMilliseconds(250);

    private readonly ManualResetEventSlim _hookReady = new();
    private Thread? _hookThread;
    private uint _hookThreadId;
    private nint _hookId;
    private LowLevelMouseProc? _proc;
    private volatile bool _stopping;

    public event EventHandler<ScreenScrollDelta>? Scrolled;
    public event EventHandler<ScreenClick>? Clicked;

    public void Start()
    {
        if (_hookThread is { IsAlive: true })
        {
            // Already pumping: re-install the hook, which Windows may have dropped without any notice.
            if (_hookThreadId != 0) PostThreadMessage(_hookThreadId, WM_APP_REHOOK, nint.Zero, nint.Zero);
            return;
        }
        _stopping = false;
        _hookReady.Reset();
        _hookThread = new Thread(HookThreadMain) { IsBackground = true, Name = "AutherScrollHook" };
        _hookThread.Start();
        _hookReady.Wait(TimeSpan.FromSeconds(5));
    }

    private void HookThreadMain()
    {
        _hookThreadId = GetCurrentThreadId();
        _proc = HookCallback;
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        var moduleHandle = curModule is not null ? GetModuleHandle(curModule.ModuleName) : nint.Zero;

        while (!_stopping)
        {
            _hookId = SetWindowsHookEx(WH_MOUSE_LL, _proc, moduleHandle, 0);
            _hookReady.Set();
            try
            {
                if (_hookId == nint.Zero)
                {
                    Thread.Sleep(500); // transient failure (desktop switch, hook budget): retry shortly
                    continue;
                }

                var got = 0;
                while (!_stopping && (got = GetMessage(out var msg, nint.Zero, 0, 0)) > 0)
                {
                    if (msg.message == WM_APP_REHOOK) break;
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
                if (got < 0) Thread.Sleep(100); // GetMessage failed: never spin on a persistent error
            }
            catch { }
            finally
            {
                if (_hookId != nint.Zero)
                {
                    try { UnhookWindowsHookEx(_hookId); } catch { }
                }
                _hookId = nint.Zero;
            }
        }
        _hookThreadId = 0;
    }

    public void Stop()
    {
        _stopping = true;
        var thread = _hookThread;
        if (thread is null) return;
        if (_hookThreadId != 0) PostThreadMessage(_hookThreadId, WM_QUIT, nint.Zero, nint.Zero);
        try { thread.Join(TimeSpan.FromSeconds(2)); } catch { }
        _hookThread = null;
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            if (nCode >= 0)
            {
                var msg = wParam.ToInt32();
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if (msg == WM_LBUTTONUP && Clicked is { } clicked)
                {
                    clicked(this, new ScreenClick(info.pt.X, info.pt.Y, DateTimeOffset.UtcNow));
                }
                else if (msg is WM_MOUSEWHEEL or WM_MOUSEHWHEEL)
                {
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
        }
        catch { /* An exception escaping a hook callback breaks the chain for every app. */ }
        finally
        {
            // Windows drops the hook without telling us once a callback overruns its budget:
            // have the pump install a fresh one right away.
            if (Stopwatch.GetElapsedTime(started) > SlowCallback && _hookThreadId != 0)
                PostThreadMessage(_hookThreadId, WM_APP_REHOOK, nint.Zero, nint.Zero);
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        Stop();
        _hookReady.Dispose();
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public int pt_x;
        public int pt_y;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(nint hhk);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint idThread, uint msg, nint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint GetModuleHandle(string? lpModuleName);
}
