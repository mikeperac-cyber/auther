using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Auther.Platform;

public sealed record HotkeyEventArgs(string Action, bool IsKeyDown);

/// <summary>
/// Global low-level keyboard hook supporting Wake (Alt+Space), Dictation (Right Ctrl / Win+Alt),
/// and contextual Escape interruption without stealing foreground focus.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;

    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_SPACE = 0x20;
    private const uint VK_MENU = 0x12;
    private const uint VK_RCONTROL = 0xA3;

    private nint _hookId;
    private LowLevelKeyboardProc? _proc;
    private bool _dictationKeyDown;
    private volatile bool _escapeCaptureEnabled;

    public event EventHandler? WakeTriggered;
    public event EventHandler<bool>? DictationKeyChanged;
    public event EventHandler? EscapeTriggered;

    public bool EscapeCaptureEnabled
    {
        get => _escapeCaptureEnabled;
        set => _escapeCaptureEnabled = value;
    }

    public void Start()
    {
        if (_hookId != nint.Zero) return;
        _proc = HookCallback;
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        var moduleHandle = curModule is not null ? GetModuleHandle(curModule.ModuleName) : nint.Zero;
        _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, moduleHandle, 0);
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
            var isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            var isUp = msg is WM_KEYUP or WM_SYSKEYUP;
            var vkCode = (uint)Marshal.ReadInt32(lParam);

            var altDown = (GetAsyncKeyState((int)VK_MENU) & 0x8000) != 0;
            if (vkCode == VK_SPACE && altDown && isDown)
            {
                WakeTriggered?.Invoke(this, EventArgs.Empty);
                return new nint(1); // suppress system menu chime
            }
            else if (vkCode == VK_RCONTROL)
            {
                if (isDown && !_dictationKeyDown)
                {
                    _dictationKeyDown = true;
                    DictationKeyChanged?.Invoke(this, true);
                }
                else if (isUp && _dictationKeyDown)
                {
                    _dictationKeyDown = false;
                    DictationKeyChanged?.Invoke(this, false);
                }
            }
            else if (vkCode == VK_ESCAPE && isDown && _escapeCaptureEnabled)
            {
                EscapeTriggered?.Invoke(this, EventArgs.Empty);
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose() => Stop();

    private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandle(string? lpModuleName);
}
