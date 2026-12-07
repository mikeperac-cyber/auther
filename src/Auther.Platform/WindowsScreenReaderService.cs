using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Auther.Contracts;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Auther.Platform;

/// <summary>
/// High-speed native Windows 10/11 WinRT OCR desktop reader.
/// Extracts visible text lines and normalized 0-1000 bounding boxes directly from the live screen
/// completely offline (~80-150ms) so Auther can read aloud, summarize, highlight, and click text
/// inside any modern app (Chrome, Edge, PDFs, Electron, VS Code, Notion, Slack, games).
/// </summary>
public sealed class WindowsScreenReaderService : IScreenReaderService
{
    private readonly IScreenCaptureService _capture;
    private readonly IUiaService _uia;
    private readonly OcrEngine? _ocrEngine;
    private readonly object _snapshotLock = new();
    private ScreenReadingSnapshot? _cachedSnapshot;
    private DateTimeOffset _cachedAt = DateTimeOffset.MinValue;

    /// <summary>Short TTL so bursts of lookups within one tool call (multi-element draw, click+verify)
    /// share a single capture+OCR pass instead of re-scanning the whole screen per query.</summary>
    private static readonly TimeSpan SnapshotTtl = TimeSpan.FromMilliseconds(3000);

    /// <summary>OCR input is downscaled to this max edge before recognition. Bounding boxes are
    /// normalized 0-1000, so resolution doesn't change results — it just cuts WinRT OCR cost
    /// dramatically on 1440p/4K displays.</summary>
    private const int OcrMaxEdgePx = 1600;

    public WindowsScreenReaderService(IScreenCaptureService capture, IUiaService uia)
    {
        _capture = capture;
        _uia = uia;
        _ocrEngine = OcrEngine.TryCreateFromUserProfileLanguages()
            ?? OcrEngine.TryCreateFromLanguage(new Language("en-US"));
    }

    public async Task<ScreenReadingSnapshot> ReadScreenAsync(CancellationToken ct = default)
    {
        var activeDevice = _capture.GetActiveDisplay().DeviceName;
        lock (_snapshotLock)
        {
            if (IsCacheUsable(_cachedSnapshot, _cachedAt, DateTimeOffset.UtcNow, activeDevice))
                return _cachedSnapshot!;
        }
        return await ReadFreshScreenAsync(ct);
    }

    /// <summary>A cached read is reused only while fresh and only for the monitor the user is on now.</summary>
    internal static bool IsCacheUsable(ScreenReadingSnapshot? cached, DateTimeOffset cachedAt, DateTimeOffset now, string activeDeviceName) =>
        cached is not null && now - cachedAt < SnapshotTtl &&
        string.Equals(cached.Display.DeviceName, activeDeviceName, StringComparison.OrdinalIgnoreCase);

    public async Task<ScreenReadingSnapshot> ReadFreshScreenAsync(CancellationToken ct = default)
    {
        var snap = await CaptureAndRecognizeAsync(ct);
        lock (_snapshotLock)
        {
            _cachedSnapshot = snap;
            _cachedAt = DateTimeOffset.UtcNow;
        }
        return snap;
    }

    private async Task<ScreenReadingSnapshot> CaptureAndRecognizeAsync(CancellationToken ct)
    {
        var display = _capture.GetActiveDisplay();
        var fg = _uia.GetForegroundSignature();

        if (_ocrEngine is null)
            return new ScreenReadingSnapshot(fg, string.Empty, [], display, DateTimeOffset.UtcNow);

        Bitmap? bmp = null;
        try
        {
            bmp = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var (sw, sh) = DxgiScreenCaptureService.ComputeScaledSize(display.WidthPx, display.HeightPx, OcrMaxEdgePx);
                var captured = new Bitmap(display.WidthPx, display.HeightPx, PixelFormat.Format32bppArgb);
                try
                {
                    using (var g = Graphics.FromImage(captured))
                        g.CopyFromScreen(display.OriginX, display.OriginY, 0, 0,
                            new Size(display.WidthPx, display.HeightPx));

                    if (sw == captured.Width && sh == captured.Height)
                        return captured;

                    var scaled = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
                    try
                    {
                        using var g = Graphics.FromImage(scaled);
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.DrawImage(captured, new Rectangle(0, 0, sw, sh),
                            0, 0, captured.Width, captured.Height, GraphicsUnit.Pixel);
                        captured.Dispose();
                        return scaled;
                    }
                    catch
                    {
                        scaled.Dispose();
                        throw;
                    }
                }
                catch
                {
                    captured.Dispose();
                    throw;
                }
            }, ct);

            return await RecognizeBitmapAsync(bmp, display, fg, ct);
        }
        catch when (!ct.IsCancellationRequested)
        {
            return new ScreenReadingSnapshot(fg, string.Empty, [], display, DateTimeOffset.UtcNow);
        }
        finally
        {
            bmp?.Dispose();
        }
    }

    public async Task<ScreenReadingSnapshot> RecognizeBitmapAsync(
        Bitmap bmp,
        DisplayInfo display,
        ForegroundSignature fg,
        CancellationToken ct = default)
    {
        if (_ocrEngine is null)
            return new ScreenReadingSnapshot(fg, string.Empty, [], display, DateTimeOffset.UtcNow);

        var width = bmp.Width;
        var height = bmp.Height;
        var rect = new Rectangle(0, 0, width, height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] pixels;
        try
        {
            pixels = new byte[Math.Abs(data.Stride) * height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        using var softBmp = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        softBmp.CopyFromBuffer(pixels.AsBuffer());

        var result = await _ocrEngine.RecognizeAsync(softBmp).AsTask(ct);
        var lines = new List<ScreenTextLine>(result.Lines.Count);

        foreach (var line in result.Lines)
        {
            var text = line.Text?.Trim();
            if (string.IsNullOrWhiteSpace(text) || line.Words.Count == 0) continue;

            double minX = double.MaxValue, minY = double.MaxValue, maxX = 0, maxY = 0;
            foreach (var w in line.Words)
            {
                var r = w.BoundingRect;
                if (r.X < minX) minX = r.X;
                if (r.Y < minY) minY = r.Y;
                if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
            }

            // Skip Auther's own top pill bar region so we don't read our own chrome.
            // The bitmap may be downscaled, so scale the ~48px pill height proportionally.
            var pillPx = display.HeightPx > 0 ? 48.0 * (height / (double)display.HeightPx) : 48.0;
            if (minY < pillPx && minX > width * 0.25 && maxX < width * 0.75) continue;

            var normRect = NormalizedRect.Clamped(
                (minX / width) * 1000.0,
                (minY / height) * 1000.0,
                ((maxX - minX) / width) * 1000.0,
                ((maxY - minY) / height) * 1000.0);

            lines.Add(new ScreenTextLine(text, normRect));
        }

        // Order naturally top-to-bottom, left-to-right
        lines.Sort((a, b) =>
        {
            var yDiff = a.Bounds.Y - b.Bounds.Y;
            if (Math.Abs(yDiff) > 12.0) return yDiff.CompareTo(0);
            return a.Bounds.X.CompareTo(b.Bounds.X);
        });

        var fullText = string.Join("\n", lines.Select(l => l.Text));
        return new ScreenReadingSnapshot(fg, fullText, lines, display, DateTimeOffset.UtcNow);
    }

    public async Task<NormalizedRect?> FindTextBoundsAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var snap = await ReadScreenAsync(ct);
        return MatchQueryInSnapshot(snap, query);
    }

    public static NormalizedRect? MatchQueryInSnapshot(ScreenReadingSnapshot snap, string query)
    {
        var q = query.Trim();
        if (string.IsNullOrWhiteSpace(q)) return null;

        var exact = snap.Lines.FirstOrDefault(l => l.Text.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact.Bounds;

        var contains = snap.Lines.FirstOrDefault(l => l.Text.Contains(q, StringComparison.OrdinalIgnoreCase));
        if (contains is not null) return contains.Bounds;

        var tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length > 1)
        {
            var best = snap.Lines
                .Select(l => (Line: l, Score: tokens.Count(t => l.Text.Contains(t, StringComparison.OrdinalIgnoreCase))))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .FirstOrDefault();
            if (best.Line is not null) return best.Line.Bounds;
        }
        return null;
    }

    /// <summary>
    /// Resolves click targets only when exactly one OCR line equals the normalized query.
    /// OCR bounds cover complete lines, so substring matches are unsafe for clicking. The drawing
    /// matcher above intentionally retains its existing fuzzy behavior.
    /// </summary>
    public static bool TryMatchUniqueQueryInSnapshot(
        ScreenReadingSnapshot snap,
        string query,
        out NormalizedRect bounds)
    {
        bounds = default;
        var normalizedQuery = UiaSnapper.NormalizeMatchText(query);
        if (normalizedQuery.Length == 0) return false;

        var exact = snap.Lines.Where(line => string.Equals(
            UiaSnapper.NormalizeMatchText(line.Text), normalizedQuery, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length == 1)
        {
            bounds = exact[0].Bounds;
            return true;
        }
        return false;
    }

    public static string BuildCompactDigest(ScreenReadingSnapshot snap, int maxLines = 18)
    {
        var title = string.IsNullOrWhiteSpace(snap.Foreground.WindowTitle)
            ? snap.Foreground.ProcessName
            : $"{snap.Foreground.ProcessName} — {snap.Foreground.WindowTitle}";
        if (snap.Lines.Count == 0)
            return $"Looking at {title}. No readable text was detected on screen.";

        var meaningful = snap.Lines
            .Where(l => l.Text.Length >= 3)
            .Take(maxLines)
            .Select(l => l.Text);
        return $"Screen ({title}):\n" + string.Join("\n", meaningful);
    }
}
