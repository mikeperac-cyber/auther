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

    public WindowsScreenReaderService(IScreenCaptureService capture, IUiaService uia)
    {
        _capture = capture;
        _uia = uia;
        _ocrEngine = OcrEngine.TryCreateFromUserProfileLanguages()
            ?? OcrEngine.TryCreateFromLanguage(new Language("en-US"));
    }

    public async Task<ScreenReadingSnapshot> ReadScreenAsync(CancellationToken ct = default)
    {
        var display = _capture.GetPrimaryDisplay();
        var fg = _uia.GetForegroundSignature();

        if (_ocrEngine is null)
            return new ScreenReadingSnapshot(fg, string.Empty, [], display, DateTimeOffset.UtcNow);

        Bitmap? bmp = null;
        try
        {
            bmp = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var captured = new Bitmap(display.WidthPx, display.HeightPx, PixelFormat.Format32bppArgb);
                using var g = Graphics.FromImage(captured);
                g.CopyFromScreen(display.OriginX, display.OriginY, 0, 0, new Size(display.WidthPx, display.HeightPx));
                return captured;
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

            // Skip Auther's own top pill bar region (top 48px centered) so we don't read our own chrome
            if (minY < 48 && minX > width * 0.25 && maxX < width * 0.75) continue;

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
