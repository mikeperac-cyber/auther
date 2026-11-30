using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Auther.Platform;

public sealed record HotkeyEventArgs(string Action, bool IsKeyDown);

/// <summary>
/// Global low-level keyboard hook supporting HeyClicky-style bindings:
/// Wake (Alt+Space), Push-to-Talk voice (Ctrl+Alt held), Text composer (Ctrl double-tap),
/// Dictation (Right Ctrl or Ctrl+Win held), Hands-free dictation (Win double-tap),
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
    private const uint VK_MENU = 0x12;      // Alt
    private const uint VK_CONTROL = 0x11;  // either Ctrl
    private const uint VK_LWIN = 0x5B;     // left Win
    private const uint VK_RCONTROL = 0xA3;

    private const int DoubleTapWindowMs = 450;

    private nint _hookId;
    private LowLevelKeyboardProc? _proc;
    private bool _dictationKeyDown;
    private bool _pttActive;
    private bool _winDictationActive;
    private bool _ctrlWasDown;
    private bool _winWasDown;
    private long _lastCtrlTapMs;
    private long _lastWinTapMs;
    private volatile bool _escapeCaptureEnabled;

    public event EventHandler? WakeTriggered;
    public event EventHandler<bool>? DictationKeyChanged;
    public event EventHandler<bool>? PushToTalkChanged;
    public event EventHandler? TextModeToggled;
    public event EventHandler? HandsFreeDictationToggled;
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

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private void EvaluateChords()
    {
        var ctrl = IsDown((int)VK_CONTROL);
        var alt = IsDown((int)VK_MENU);
        var win = IsDown((int)VK_LWIN);

        // Push-to-talk: Ctrl+Alt held together (HeyClicky "talk" binding)
        var ptt = ctrl && alt;
        if (ptt != _pttActive)
        {
            _pttActive = ptt;
            PushToTalkChanged?.Invoke(this, ptt);
        }

        // Ctrl+Win held = dictate into focused field
        var winDict = ctrl && win;
        if (winDict != _winDictationActive)
        {
            _winDictationActive = winDict;
            DictationKeyChanged?.Invoke(this, winDict);
        }

        var now = Environment.TickCount64;

        // Ctrl double-tap = text composer toggle
        if (ctrl && !_ctrlWasDown)
        {
            if (now - _lastCtrlTapMs < DoubleTapWindowMs) TextModeToggled?.Invoke(this, EventArgs.Empty);
            _lastCtrlTapMs = now;
        }
        _ctrlWasDown = ctrl;

        // Win double-tap = hands-free dictation toggle
        if (win && !_winWasDown)
        {
            if (now - _lastWinTapMs < DoubleTapWindowMs) HandsFreeDictationToggled?.Invoke(this, EventArgs.Empty);
            _lastWinTapMs = now;
        }
        _winWasDown = win;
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

            // Chord evaluation on every key transition (modifier state via GetAsyncKeyState)
            if (isDown || isUp) EvaluateChords();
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
