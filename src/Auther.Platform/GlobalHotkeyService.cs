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
    private const uint VK_LCONTROL = 0xA2;
    private const uint VK_LWIN = 0x5B;     // left Win
    private const uint VK_RCONTROL = 0xA3;
    private const uint VK_LMENU = 0xA4;
    private const uint VK_RMENU = 0xA5;
    private const uint VK_RWIN = 0x5C;

    private const int DoubleTapWindowMs = 450;

    private nint _hookId;
    private LowLevelKeyboardProc? _proc;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private readonly ManualResetEventSlim _hookReady = new();
    private bool _dictationKeyDown;
    private bool _spaceDown;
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

    /// <summary>
    /// Installs the hook on a dedicated message-pumping thread. WH_KEYBOARD_LL callbacks must be
    /// dispatched by the installing thread's message loop; keeping it off the UI thread means a busy
    /// UI (LLM streaming, UIA, TTS) can no longer cause Windows to silently drop hotkey events.
    /// </summary>
    public void Start()
    {
        if (_hookThread is { IsAlive: true }) return;
        _hookReady.Reset();
        _hookThread = new Thread(HookThreadMain) { IsBackground = true, Name = "AutherHotkeyHook" };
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
        _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, moduleHandle, 0);
        _hookReady.Set();
        if (_hookId == nint.Zero) return;

        while (GetMessage(out var msg, nint.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }

        UnhookWindowsHookEx(_hookId);
        _hookId = nint.Zero;
    }

    public void Stop()
    {
        if (_hookThreadId != 0)
        {
            PostThreadMessage(_hookThreadId, WM_QUIT, 0, 0);
            _hookThreadId = 0;
        }
        try { _hookThread?.Join(TimeSpan.FromSeconds(2)); } catch { }
        _hookThread = null;
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// Chord state is folded in from the hook's own event: inside a WH_KEYBOARD_LL callback GetAsyncKeyState
    /// does not yet reflect the key being delivered, which used to make Ctrl+Alt push-to-talk fire on release
    /// instead of press. For every other key the async state is accurate and also self-heals after a missed event.
    /// </summary>
    private void EvaluateChords(uint vkCode, bool isDown)
    {
        bool Down(uint vk) => vk == vkCode ? isDown : IsDown((int)vk);
        var ctrl = Down(VK_LCONTROL) || Down(VK_RCONTROL);
        var alt = Down(VK_LMENU) || Down(VK_RMENU);
        var win = Down(VK_LWIN) || Down(VK_RWIN);

        // Push-to-talk: true the moment the last key of Ctrl+Alt goes down, false as soon as either goes up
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
        // An exception escaping a hook callback can break the chain for every app — never let it out.
        try
        {
            if (nCode >= 0)
            {
            var msg = wParam.ToInt32();
            var isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            var isUp = msg is WM_KEYUP or WM_SYSKEYUP;
            var vkCode = (uint)Marshal.ReadInt32(lParam);

            var altDown = (GetAsyncKeyState((int)VK_MENU) & 0x8000) != 0;
            if (vkCode == VK_SPACE)
            {
                // Edge-triggered: holding Alt+Space must not retrigger on key auto-repeat.
                if (isDown && altDown)
                {
                    if (!_spaceDown)
                    {
                        _spaceDown = true;
                        WakeTriggered?.Invoke(this, EventArgs.Empty);
                    }
                    return new nint(1); // suppress system menu chime
                }
                if (isUp) _spaceDown = false;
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

                // Chord evaluation on every key transition, with the current key's state taken from the event
                if (isDown || isUp) EvaluateChords(vkCode, isDown);
            }
        }
        catch { }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        Stop();
        _hookReady.Dispose();
    }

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

    private const int WM_QUIT = 0x0012;

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint msg, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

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
}
