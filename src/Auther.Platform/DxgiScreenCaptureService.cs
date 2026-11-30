using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Auther.Contracts;

namespace Auther.Platform;

/// <summary>Multi-monitor display enumerator and fast JPEG screen capture service.</summary>
public sealed class DxgiScreenCaptureService : IScreenCaptureService
{
    public DisplayInfo GetPrimaryDisplay()
    {
        var displays = GetDisplays();
        return displays.FirstOrDefault(d => d.IsPrimary)
            ?? displays.FirstOrDefault()
            ?? new DisplayInfo("PRIMARY", 0, 0, GetSystemMetrics(0), GetSystemMetrics(1), 1.0, true);
    }

    public IReadOnlyList<DisplayInfo> GetDisplays()
    {
        var list = new List<DisplayInfo>();
        EnumDisplayMonitors(nint.Zero, nint.Zero, (nint hMon, nint _, ref Win32WindowHelper.RECT _, nint _) =>
        {
            var info = new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref info))
            {
                var scale = 1.0;
                if (GetDpiForMonitor(hMon, 0, out var dpiX, out _) == 0 && dpiX > 0)
                    scale = dpiX / 96.0;

                list.Add(new DisplayInfo(
                    DeviceName: info.szDevice,
                    OriginX: info.rcMonitor.Left,
                    OriginY: info.rcMonitor.Top,
                    WidthPx: Math.Max(1, info.rcMonitor.Right - info.rcMonitor.Left),
                    HeightPx: Math.Max(1, info.rcMonitor.Bottom - info.rcMonitor.Top),
                    ScaleFactor: scale,
                    IsPrimary: (info.dwFlags & 1) != 0));
            }
            return true;
        }, nint.Zero);
        return list;
    }

    public Task<(string Base64Jpeg, int Width, int Height, DisplayInfo Display)> CaptureScreenAsync(
        int maxEdgePx = 1280,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var display = GetPrimaryDisplay();
            using var raw = new Bitmap(display.WidthPx, display.HeightPx, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(raw))
            {
                g.CopyFromScreen(display.OriginX, display.OriginY, 0, 0, new Size(display.WidthPx, display.HeightPx));
            }

            var (targetW, targetH) = ComputeScaledSize(display.WidthPx, display.HeightPx, maxEdgePx);
            using var scaled = targetW == display.WidthPx && targetH == display.HeightPx
                ? new Bitmap(raw)
                : new Bitmap(raw, new Size(targetW, targetH));

            using var ms = new MemoryStream();
            var jpegEncoder = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(Encoder.Quality, 75L);
            scaled.Save(ms, jpegEncoder, encParams);
            return (Convert.ToBase64String(ms.ToArray()), targetW, targetH, display);
        }, ct);
    }

    public static (int Width, int Height) ComputeScaledSize(int srcW, int srcH, int maxEdge)
    {
        if (maxEdge <= 0 || (srcW <= maxEdge && srcH <= maxEdge))
            return (Math.Max(1, srcW), Math.Max(1, srcH));
        var scale = maxEdge / (double)Math.Max(srcW, srcH);
        return (Math.Max(1, (int)Math.Round(srcW * scale)), Math.Max(1, (int)Math.Round(srcH * scale)));
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref Win32WindowHelper.RECT lprcMonitor, nint dwData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFOEX
    {
        public uint cbSize;
        public Win32WindowHelper.RECT rcMonitor;
        public Win32WindowHelper.RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFOEX lpmi);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
