using System.Runtime.InteropServices.WindowsRuntime;
using Tibiantislyzer.Models;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Tibiantislyzer.Capture;

/// <summary>
/// Thread-safe Windows WinRT OCR reader for Tibiantis:
/// 1) Default Chat / Status Bar (tight-cropped & clamped to OcrEngine.MaxImageDimension so 1440p/4K never silently fails)
/// 2) Automatic center-screen Viewport Look scanner (isolates Tibia 7.72's bright green #00F000 "You see..." text).
/// </summary>
public sealed class ServerLogOcr : IDisposable
{
    private readonly OcrEngine? _engine;
    private readonly int _maxDim;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private byte[]? _ocrBuffer;
    private List<string> _previousChatLines = new();
    private readonly Dictionary<string, DateTime> _chatCooldown = new(StringComparer.OrdinalIgnoreCase);
    private bool _chatSeeded;

    private readonly Dictionary<string, DateTime> _lookCooldown = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _disposed;

    public bool IsAvailable => _engine is not null;

    public ServerLogOcr()
    {
        _engine = OcrEngine.TryCreateFromLanguage(new Language("en-US"))
               ?? OcrEngine.TryCreateFromUserProfileLanguages();
        _maxDim = (int)Math.Min(int.MaxValue, OcrEngine.MaxImageDimension);
        if (_maxDim <= 0) _maxDim = 2600;
    }

    public void ResetHistory()
    {
        if (_disposed) return;
        try
        {
            _gate.Wait();
            try
            {
                _previousChatLines.Clear();
                _chatCooldown.Clear();
                _lookCooldown.Clear();
                _chatSeeded = false;
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Reads new lines from the calibrated Default Chat / Status Bar region.
    /// Tight-crops to active text pixels first so wide 1440p/4K chat boxes never exceed OcrEngine.MaxImageDimension.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadNewLinesAsync(CapturedFrame frame, RectConfig region, CancellationToken ct = default)
    {
        if (_disposed || _engine is null || !region.IsValid)
            return Array.Empty<string>();

        int x0 = Math.Clamp(region.X, 0, frame.Width - 1);
        int y0 = Math.Clamp(region.Y, 0, frame.Height - 1);
        int w = Math.Min(region.Width, frame.Width - x0);
        int h = Math.Min(region.Height, frame.Height - y0);
        if (w < 20 || h < 10)
            return Array.Empty<string>();

        // Find tight bounding box of text pixels before upscaling (dramatically faster and avoids MaxImageDimension overflow)
        if (!TryFindTextBounds(frame, x0, y0, w, h, IsTibiaMessagePixel, minPixels: 12, out int bx, out int by, out int bw, out int bh))
            return Array.Empty<string>();

        await _gate.WaitAsync(ct);
        try
        {
            if (_disposed) return Array.Empty<string>();

            var rawLines = await RecognizeRegionUnsafeAsync(frame, bx, by, bw, bh, IsTibiaMessagePixel, ct);
            var currentLines = MergeWrappedLines(rawLines);
            var now = DateTime.UtcNow;
            PruneCooldowns(_chatCooldown, now, 10.0);

            if (currentLines.Count == 0)
            {
                _previousChatLines.Clear();
                _chatSeeded = true;
                return Array.Empty<string>();
            }

            if (!_chatSeeded)
            {
                _chatSeeded = true;
                _previousChatLines = currentLines;
                foreach (var line in currentLines)
                    _chatCooldown[NormalizeFingerprint(line)] = now;
                return Array.Empty<string>();
            }

            var newLines = new List<string>();
            int overlap = FindOverlap(_previousChatLines, currentLines);

            if (overlap > 0)
            {
                for (int i = overlap; i < currentLines.Count; i++)
                {
                    newLines.Add(currentLines[i]);
                    _chatCooldown[NormalizeFingerprint(currentLines[i])] = now;
                }
            }
            else
            {
                foreach (var line in currentLines)
                {
                    string fp = NormalizeFingerprint(line);
                    if (string.IsNullOrEmpty(fp)) continue;
                    if (!_chatCooldown.TryGetValue(fp, out var lastSeen) || (now - lastSeen).TotalSeconds >= 4.5)
                    {
                        newLines.Add(line);
                        _chatCooldown[fp] = now;
                    }
                }
            }

            _previousChatLines = currentLines;
            return newLines;
        }
        finally
        {
            try { _gate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>
    /// Automatically scans the game viewport for Tibia 7.72's bright green (#00F000) "You see..." Look text.
    /// Zero calibration required; costs ~0.3ms when no green message is visible on screen.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadViewportLookMessagesAsync(
        CapturedFrame frame, BarConfig? hpBar, RectConfig? chatRegion, CancellationToken ct = default)
    {
        if (_disposed || _engine is null)
            return Array.Empty<string>();

        // Game viewport lies to the left of the right sidebar and above the chat box
        int rightLimit = hpBar is not null ? Math.Clamp(hpBar.X0 - 24, 200, frame.Width) : Math.Max(200, frame.Width - 190);
        int bottomLimit = chatRegion is { IsValid: true } && chatRegion.Y > 200
            ? Math.Min(chatRegion.Y - 4, frame.Height)
            : Math.Max(200, frame.Height - 160);

        // Center-screen green Look text sits horizontally centered and vertically in the middle/lower-middle of the viewport
        int scanX = Math.Max(0, rightLimit / 10);
        int scanW = Math.Max(0, rightLimit - scanX * 2);
        int scanY = Math.Max(20, bottomLimit / 5);
        int scanH = Math.Max(0, bottomLimit - scanY - 12);
        if (scanW < 80 || scanH < 40)
            return Array.Empty<string>();

        // Fast 2px-strided scan for bright Tibia Look green (#00F000)
        if (!TryFindTextBounds(frame, scanX, scanY, scanW, scanH, IsLookGreenPixel, minPixels: 18, out int bx, out int by, out int bw, out int bh, stride: 2))
            return Array.Empty<string>();

        // Expand slightly after strided scan so full glyph edges are included
        int ex0 = Math.Max(0, bx - 8);
        int ey0 = Math.Max(0, by - 6);
        int ex1 = Math.Min(frame.Width, bx + bw + 8);
        int ey1 = Math.Min(frame.Height, by + bh + 6);

        await _gate.WaitAsync(ct);
        try
        {
            if (_disposed) return Array.Empty<string>();

            var rawLines = await RecognizeRegionUnsafeAsync(frame, ex0, ey0, ex1 - ex0, ey1 - ey0, IsLookGreenPixel, ct);
            var merged = MergeWrappedLines(rawLines);
            var now = DateTime.UtcNow;
            PruneCooldowns(_lookCooldown, now, 8.0);

            var newLines = new List<string>();
            foreach (var line in merged)
            {
                string fp = NormalizeFingerprint(line);
                if (fp.Length < 6) continue;
                // Tibia shows center-screen Look messages for ~4 seconds; 4.5s cooldown prevents duplicates while allowing another Look right after
                if (!_lookCooldown.TryGetValue(fp, out var lastSeen) || (now - lastSeen).TotalSeconds >= 4.5)
                {
                    newLines.Add(line);
                    _lookCooldown[fp] = now;
                }
            }

            return newLines;
        }
        finally
        {
            try { _gate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task<List<string>> RecognizeRegionUnsafeAsync(
        CapturedFrame frame, int x0, int y0, int w, int h, Func<byte, byte, byte, bool> pixelPredicate, CancellationToken ct)
    {
        if (w <= 0 || h <= 0 || _engine is null)
            return new List<string>();

        // Cap width & height cleanly within OcrEngine.MaxImageDimension
        int maxW = Math.Min(w, _maxDim);
        int maxH = Math.Min(h, _maxDim);
        int scale = 3;
        while (scale > 1 && (maxW * scale > _maxDim || maxH * scale > _maxDim))
            scale--;

        int sw = maxW * scale;
        int sh = maxH * scale;
        int neededBytes = sw * sh * 4;

        if (_ocrBuffer is null || _ocrBuffer.Length < neededBytes || _ocrBuffer.Length > neededBytes * 3)
            _ocrBuffer = new byte[neededBytes];
        byte[] bgra = _ocrBuffer;

        for (int y = 0; y < maxH; y++)
        {
            for (int x = 0; x < maxW; x++)
            {
                frame.TryGetRgb(x0 + x, y0 + y, out var r, out var g, out var b);
                byte val = pixelPredicate(r, g, b) ? (byte)0 : (byte)255;

                for (int sy = 0; sy < scale; sy++)
                {
                    int dstRow = (y * scale + sy) * sw;
                    for (int sx = 0; sx < scale; sx++)
                    {
                        int idx = (dstRow + x * scale + sx) * 4;
                        bgra[idx] = val;
                        bgra[idx + 1] = val;
                        bgra[idx + 2] = val;
                        bgra[idx + 3] = 255;
                    }
                }
            }
        }

        using var softwareBitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, sw, sh, BitmapAlphaMode.Premultiplied);
        softwareBitmap.CopyFromBuffer(bgra.AsBuffer(0, neededBytes));

        var result = await _engine.RecognizeAsync(softwareBitmap).AsTask(ct);
        return result?.Lines
            .Select(l => l.Text.Trim())
            .Where(t => t.Length >= 4)
            .ToList() ?? new List<string>();
    }

    private static bool TryFindTextBounds(
        CapturedFrame frame, int x0, int y0, int w, int h,
        Func<byte, byte, byte, bool> predicate, int minPixels,
        out int bx, out int by, out int bw, out int bh, int stride = 1)
    {
        int minX = int.MaxValue, minY = int.MaxValue;
        int maxX = int.MinValue, maxY = int.MinValue;
        int count = 0;

        for (int y = 0; y < h; y += stride)
        {
            for (int x = 0; x < w; x += stride)
            {
                if (frame.TryGetRgb(x0 + x, y0 + y, out var r, out var g, out var b) && predicate(r, g, b))
                {
                    count++;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (count < minPixels || maxX <= minX || maxY <= minY)
        {
            bx = by = bw = bh = 0;
            return false;
        }

        int pad = 4;
        int left = Math.Max(x0, x0 + minX - pad);
        int top = Math.Max(y0, y0 + minY - pad);
        int right = Math.Min(x0 + w, x0 + maxX + pad + 1);
        int bottom = Math.Min(y0 + h, y0 + maxY + pad + 1);
        bx = left;
        by = top;
        bw = right - left;
        bh = bottom - top;
        return bw >= 12 && bh >= 8;
    }

    /// <summary>
    /// Tibia 7.72 center-screen Look message green is exact RGB(0, 240, 0) (outlined in black).
    /// Much stricter than grass tiles (which have R >= 30, G <= 165, B >= 15).
    /// </summary>
    private static bool IsLookGreenPixel(byte r, byte g, byte b) =>
        g >= 205 && r <= 35 && b <= 35;

    private static bool IsTibiaMessagePixel(byte r, byte g, byte b)
    {
        int max = Math.Max(r, Math.Max(g, b));
        int min = Math.Min(r, Math.Min(g, b));

        // 1) Look / info green
        if (g >= 170 && g - Math.Max(r, b) >= 75)
            return true;

        // 2) White / light-gray status & advancement text
        if (min >= 165 && max - min <= 30)
            return true;

        // 3) High-saturation chat colors: yellow, orange, red
        if (max >= 180 && max - min >= 95)
            return true;

        return false;
    }

    private static List<string> MergeWrappedLines(List<string> rawLines)
    {
        if (rawLines.Count <= 1) return rawLines;
        var merged = new List<string>(rawLines.Count);

        foreach (var line in rawLines)
        {
            if (merged.Count == 0)
            {
                merged.Add(line);
                continue;
            }

            bool isExplicitLookContinuation =
                line.StartsWith("It's ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Its ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("It weighs", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("They weigh", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("(", StringComparison.Ordinal);

            if (isExplicitLookContinuation)
            {
                merged[^1] = merged[^1] + " " + line;
                continue;
            }

            bool startsNewMessage =
                line.StartsWith("You ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Loot ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Using ", StringComparison.OrdinalIgnoreCase) ||
                HasTimestampPrefix(line) ||
                LooksLikeSpeakerLine(line);

            string prev = merged[^1];
            bool prevEndedSentence = prev.EndsWith('.') || prev.EndsWith('!') || prev.EndsWith('?');

            if (!startsNewMessage && !prevEndedSentence)
                merged[^1] = prev + " " + line;
            else
                merged.Add(line);
        }

        return merged;
    }

    private static bool HasTimestampPrefix(string line) =>
        line.Length >= 5 && char.IsDigit(line[0]) && (line[1] == ':' || (char.IsDigit(line[1]) && line[2] == ':'));

    private static bool LooksLikeSpeakerLine(string line)
    {
        int colonIdx = line.IndexOf(':');
        if (colonIdx is < 2 or > 30) return false;
        string prefix = line[..colonIdx];
        return !prefix.Contains('(')
            && !prefix.EndsWith("Def", StringComparison.OrdinalIgnoreCase)
            && !prefix.EndsWith("Atk", StringComparison.OrdinalIgnoreCase)
            && !prefix.EndsWith("Arm", StringComparison.OrdinalIgnoreCase)
            && !prefix.EndsWith("Vol", StringComparison.OrdinalIgnoreCase);
    }

    private static void PruneCooldowns(Dictionary<string, DateTime> dict, DateTime now, double ttlSec)
    {
        if (dict.Count == 0) return;
        var expired = dict
            .Where(kv => (now - kv.Value).TotalSeconds >= ttlSec)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var k in expired)
            dict.Remove(k);
    }

    private static int FindOverlap(List<string> prev, List<string> curr)
    {
        int maxPossible = Math.Min(prev.Count, curr.Count);
        for (int k = maxPossible; k >= 1; k--)
        {
            bool allMatch = true;
            for (int i = 0; i < k; i++)
            {
                if (!LinesSimilar(prev[prev.Count - k + i], curr[i]))
                {
                    allMatch = false;
                    break;
                }
            }
            if (allMatch)
                return k;
        }
        return 0;
    }

    private static bool LinesSimilar(string a, string b)
    {
        var na = NormalizeFingerprint(a);
        var nb = NormalizeFingerprint(b);
        if (na == nb) return true;
        if (Math.Abs(na.Length - nb.Length) > 3) return false;
        int minLen = Math.Min(na.Length, nb.Length);
        if (minLen == 0) return false;
        int matches = 0;
        for (int i = 0; i < minLen; i++)
            if (na[i] == nb[i]) matches++;
        return (double)matches / Math.Max(na.Length, nb.Length) >= 0.85;
    }

    private static string NormalizeFingerprint(string line)
    {
        var chars = line.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray();
        return new string(chars);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gate.Dispose();
    }
}
