using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Auther.Platform;

/// <summary>
/// Native Win32 system tray icon and right-click context menu on a dedicated message-pump thread
/// (zero WinForms dependency, crisp custom vector icon, clean teardown on exit).
/// </summary>
public sealed class SystemTrayService : IDisposable
{
    private const uint WM_TRAYICON = 0x8001;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_QUIT = 0x0012;
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_RIGHTBUTTON = 0x0002;

    private const uint CMD_OPEN = 1001;
    private const uint CMD_READ = 1002;
    private const uint CMD_NOTE = 1003;
    private const uint CMD_SHELF = 1004;
    private const uint CMD_VOICE = 1005;
    private const uint CMD_SETTINGS = 1006;
    private const uint CMD_QUIT = 1099;

    public event EventHandler<string>? ActionInvoked;

    private Thread? _thread;
    private nint _hwnd;
    private nint _hIcon;
    private WndProcDelegate? _wndProc;
    private bool _disposed;

    public void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(RunMessageLoop) { IsBackground = true, Name = "AutherTrayLoop" };
        _thread.Start();
    }

    private void RunMessageLoop()
    {
        try
        {
            var className = "AutherTrayWindowClass_" + Guid.NewGuid().ToString("N")[..8];
            _wndProc = WindowProc;

            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = GetModuleHandle(null),
                lpszClassName = className
            };
            RegisterClassEx(ref wc);

            _hwnd = CreateWindowEx(0, className, "AutherTray", 0, 0, 0, 0, 0, new nint(-3) /* HWND_MESSAGE */, nint.Zero, wc.hInstance, nint.Zero);
            if (_hwnd == nint.Zero) return;
            if (_disposed) return; // Dispose() ran before the window existed: nothing to add

            _hIcon = CreateAutherTrayIcon();
            var nid = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_TRAYICON,
                hIcon = _hIcon,
                szTip = "Auther — Desktop AI Companion (Alt + Space)"
            };
            Shell_NotifyIcon(NIM_ADD, ref nid);
            // Dispose() may have run before the window existed (so no WM_DESTROY was posted): then the loop
            // is skipped and the icon is removed right away instead of living on as a ghost.

            while (!_disposed && GetMessage(out var msg, nint.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            // Runs on the tray thread, after the message loop: remove the icon and only then destroy it,
            // so Explorer never keeps a ghost of an icon whose process is gone.
            Shell_NotifyIcon(NIM_DELETE, ref nid);
            var icon = Interlocked.Exchange(ref _hIcon, nint.Zero);
            if (icon != nint.Zero)
            {
                DestroyIcon(icon);
            }
            _hwnd = nint.Zero;
        }
        catch { }
    }

    private nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_TRAYICON)
        {
            var evt = (uint)(lParam.ToInt64() & 0xFFFF);
            try
            {
                if (evt == WM_LBUTTONUP)
                    ActionInvoked?.Invoke(this, "open");
                else if (evt == WM_RBUTTONUP)
                    ShowContextMenu(hwnd);
            }
            catch { }
            return nint.Zero;
        }
        if (msg == WM_DESTROY)
        {
            PostQuitMessage(0);
            return nint.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void ShowContextMenu(nint hwnd)
    {
        var menu = CreatePopupMenu();
        if (menu == nint.Zero) return;
        try
        {
            AppendMenu(menu, MF_STRING, CMD_OPEN, "Open Auther  (Alt + Space)");
            AppendMenu(menu, MF_STRING, CMD_READ, "Read Screen Aloud");
            AppendMenu(menu, MF_STRING, CMD_NOTE, "New Floating Ink Note");
            AppendMenu(menu, MF_SEPARATOR, 0, string.Empty);
            AppendMenu(menu, MF_STRING, CMD_SHELF, "Work Shelf && Agents");
            AppendMenu(menu, MF_STRING, CMD_VOICE, "Voice Studio (14 Neural Voices)");
            AppendMenu(menu, MF_STRING, CMD_SETTINGS, "Settings && 128+ Apps");
            AppendMenu(menu, MF_SEPARATOR, 0, string.Empty);
            AppendMenu(menu, MF_STRING, CMD_QUIT, "Quit Auther");

            SetForegroundWindow(hwnd);
            GetCursorPos(out var pt);
            var cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, hwnd, nint.Zero);
            var action = cmd switch
            {
                CMD_OPEN => "open",
                CMD_READ => "read_screen",
                CMD_NOTE => "new_notepad",
                CMD_SHELF => "work_shelf",
                CMD_VOICE => "voice_studio",
                CMD_SETTINGS => "settings",
                CMD_QUIT => "quit",
                _ => null
            };
            if (action is not null)
                ActionInvoked?.Invoke(this, action);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static nint CreateAutherTrayIcon()
    {
        using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            // Soft obsidian circle base with subtle light rim
            using var bg = new SolidBrush(Color.FromArgb(245, 22, 22, 28));
            using var rim = new Pen(Color.FromArgb(120, 255, 255, 255), 1.5f);
            g.FillEllipse(bg, 2, 2, 28, 28);
            g.DrawEllipse(rim, 2, 2, 28, 28);

            // Signature red Auther pointer silhouette
            var pts = new[]
            {
                new PointF(10f, 7f),
                new PointF(24f, 17f),
                new PointF(16.5f, 18.2f),
                new PointF(12.2f, 24.5f)
            };
            using var red = new SolidBrush(Color.FromArgb(255, 255, 68, 58));
            g.FillPolygon(red, pts);
        }
        return bmp.GetHicon();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var thread = _thread;
        if (_hwnd != nint.Zero)
        {
            PostMessage(_hwnd, WM_DESTROY, nint.Zero, nint.Zero);
            _hwnd = nint.Zero;
        }
        // Give the pump thread a moment to run NIM_DELETE; otherwise Explorer keeps a ghost icon.
        if (thread is { IsAlive: true })
        {
            try { thread.Join(TimeSpan.FromSeconds(1)); } catch { }
        }
        // Fallback when the thread never got to it (it never started, or is stuck).
        var icon = Interlocked.Exchange(ref _hIcon, nint.Zero);
        if (icon != nint.Zero)
        {
            try { DestroyIcon(icon); } catch { }
        }
    }

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public Win32WindowHelper.POINT pt;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? lpModuleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32.dll")] private static extern sbyte GetMessage(out MSG lpMsg, nint hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern nint DefWindowProc(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint hMenu, uint uFlags, uint uIDNewItem, string lpNewItem);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(nint hMenu, uint uFlags, int x, int y, nint hWnd, nint tpm);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint hMenu);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Win32WindowHelper.POINT pt);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint hIcon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);
}
