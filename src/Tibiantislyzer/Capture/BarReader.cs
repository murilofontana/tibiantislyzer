using System.Buffers;
using Tibiantislyzer.Models;

namespace Tibiantislyzer.Capture;

/// <summary>
/// Reads HP/Mana bar fill percentage and exact Tibiantis 8px bitmap font numbers.
/// Uses ArrayPool and zero-LINQ scanning to avoid GC pressure during 4 Hz polling.
/// </summary>
public static class BarReader
{
    // Pixel-exact 8px bitmap font digits extracted directly from Tibiantis.pic (img 2 & img 4 white core)
    internal static readonly (char Digit, string[] Rows)[] DigitTemplates =
    [
        ('0', [".####.", "##..##", "##..##", "##..##", "##..##", "##..##", "##..##", ".####."]),
        ('1', [".##.", "###.", ".##.", ".##.", ".##.", ".##.", ".##.", "####"]),
        ('2', [".####.", "##..##", "....##", "...##.", "..##..", ".##...", "##....", "######"]),
        ('3', [".####.", "##..##", "....##", "..###.", "....##", "....##", "##..##", ".####."]),
        ('4', ["....#.", "...##.", "..###.", ".#.##.", "#..##.", "######", "...##.", "...##."]),
        ('5', [".#####", ".##...", ".##...", ".####.", "....##", "....##", "##..##", ".####."]),
        ('6', ["..###.", ".##...", "##....", "#####.", "##..##", "##..##", "##..##", ".####."]),
        ('7', ["######", "....##", "...##.", "...##.", "..##..", "..##..", ".##...", ".##..."]),
        ('8', [".####.", "##..##", "##..##", ".####.", "##..##", "##..##", "##..##", ".####."]),
        ('9', [".####.", "##..##", "##..##", "##..##", ".#####", "....##", "...##.", ".###.."]),
    ];

    private static int Chroma(byte r, byte g, byte b) =>
        Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));

    private static int Dominance(byte r, byte g, byte b, char channel) => channel switch
    {
        'r' => r - Math.Max(g, b),
        'g' => g - Math.Max(r, b),
        _ => b - Math.Max(r, g)
    };

    private static bool IsTextInk(byte r, byte g, byte b) =>
        Math.Min(r, Math.Min(g, b)) > 140 && Chroma(r, g, b) < 30;

    /// <summary>
    /// Auto-detects a Skills panel progress bar (Melee/Distance/Shielding green, Magic Level blue/green, or Level red).
    /// Works even if the user clicks on the empty right portion of the bar, and reads the skill level integer above it.
    /// </summary>
    public static (BarConfig Bar, int? SkillLevel)? FindSkillBar(CapturedFrame frame, int x, int y)
    {
        // Search nearby horizontally (especially leftwards) to locate the filled colored pixels and detect the bar channel
        char bestChannel = 'g';
        int bestStrength = -1;
        int bestRow = -1;

        int searchX0 = Math.Max(0, x - 150);
        int searchX1 = Math.Min(frame.Width - 1, x + 40);

        for (int yy = Math.Max(0, y - 8); yy <= Math.Min(frame.Height - 1, y + 8); yy++)
        {
            for (int xx = searchX0; xx <= searchX1; xx++)
            {
                if (!frame.TryGetRgb(xx, yy, out var r, out var g, out var b)) continue;
                int dg = g - Math.Max(r, b);
                int db = b - Math.Max(r, g);
                int dr = r - Math.Max(g, b);

                int maxD = dg;
                char ch = 'g';
                if (db > maxD) { maxD = db; ch = 'b'; }
                if (dr > maxD) { maxD = dr; ch = 'r'; }

                if (maxD > bestStrength)
                {
                    bestStrength = maxD;
                    bestChannel = ch;
                    bestRow = yy;
                }
            }
        }

        // Fallback: if bar is at 0% (no colored pixels at all), look for a dark empty bar track around y
        if (bestRow < 0 || bestStrength < 40)
        {
            bestChannel = 'g';
            bestStrength = 90;
            for (int yy = Math.Max(0, y - 5); yy <= Math.Min(frame.Height - 1, y + 5); yy++)
            {
                if (frame.TryGetRgb(x, yy, out var r, out var g, out var b) && Math.Max(r, Math.Max(g, b)) <= 52)
                {
                    bestRow = yy;
                    break;
                }
            }
            if (bestRow < 0)
                return null;
        }

        int threshold = Math.Max(35, bestStrength / 2);

        bool IsSkillBarTrackPixel(int xx)
        {
            if (!frame.TryGetRgb(xx, bestRow, out var r, out var g, out var b))
                return false;
            if (Dominance(r, g, b, bestChannel) >= threshold)
                return true;
            // Empty portion of Tibia 7.72 skill bar is dark recessed track (max <= 55), distinct from ~64-85 gray panel bg
            int max = Math.Max(r, Math.Max(g, b));
            return max <= 55 || Chroma(r, g, b) >= 12;
        }

        int x0 = x;
        while (x0 > 0 && IsSkillBarTrackPixel(x0 - 1) && x - x0 < 220) x0--;
        int x1 = x;
        while (x1 + 1 < frame.Width && IsSkillBarTrackPixel(x1 + 1) && x1 - x < 220) x1++;

        if (x1 - x0 + 1 < 40)
            return null;

        var bar = new BarConfig
        {
            X0 = x0,
            X1 = x1,
            Y = bestRow,
            Channel = bestChannel,
            Threshold = threshold
        };

        int? skillLevel = ReadSkillLevelAboveBar(frame, bar);
        return (bar, skillLevel);
    }

    /// <summary>
    /// Reads the right-aligned integer skill level printed immediately above a Skills panel progress bar.
    /// </summary>
    public static int? ReadSkillLevelAboveBar(CapturedFrame? frame, BarConfig? bar)
    {
        if (frame is null || bar is null)
            return null;

        int y0 = Math.Max(0, bar.Y - 18);
        int height = Math.Max(10, bar.Y - y0 - 1);
        var region = new RectConfig
        {
            X = bar.X0,
            Y = y0,
            Width = Math.Min(frame.Width - bar.X0, bar.X1 - bar.X0 + 8),
            Height = height
        };

        long? val = ReadNumberInRegion(frame, region);
        return val is >= 0 and <= 300 ? (int)val.Value : null;
    }

    /// <summary>
    /// Detects whether Tibiantis's red Battle List attack marker RGB(224,64,64) is visible in the calibrated Battle List area.
    /// Exact proven color & tolerance from vigia_tibia.py.
    /// </summary>
    public static bool HasBattleTarget(CapturedFrame? frame, RectConfig? battleListRegion)
    {
        if (frame is null || battleListRegion is not { IsValid: true })
            return false;

        int x0 = Math.Clamp(battleListRegion.X, 0, frame.Width - 1);
        int y0 = Math.Clamp(battleListRegion.Y, 0, frame.Height - 1);
        int x1 = Math.Min(frame.Width, x0 + battleListRegion.Width);
        int y1 = Math.Min(frame.Height, y0 + battleListRegion.Height);

        const int targetR = 224, targetG = 64, targetB = 64, tol = 16;
        int hits = 0;

        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                if (frame.TryGetRgb(x, y, out var r, out var g, out var b) &&
                    Math.Abs(r - targetR) <= tol &&
                    Math.Abs(g - targetG) <= tol &&
                    Math.Abs(b - targetB) <= tol)
                {
                    if (++hits >= 3)
                        return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Auto-detects the full horizontal bar bounds starting from a single clicked point on the filled part of the bar.
    /// </summary>
    public static BarConfig? FindBar(CapturedFrame frame, int x, int y, char channel)
    {
        int bestStrength = -1;
        int bestRow = -1;

        for (int yy = y - 12; yy <= y + 12; yy++)
        {
            int rowMax = -999;
            for (int xx = x; xx < x + 6; xx++)
            {
                if (frame.TryGetRgb(xx, yy, out var r, out var g, out var b))
                    rowMax = Math.Max(rowMax, Dominance(r, g, b, channel));
            }
            if (rowMax > bestStrength)
            {
                bestStrength = rowMax;
                bestRow = yy;
            }
        }

        if (bestRow < 0 || bestStrength < 60)
            return null;

        bool IsBarPixel(int xx) =>
            frame.TryGetRgb(xx, bestRow, out var r, out var g, out var b) && Chroma(r, g, b) >= 8;

        int x0 = x;
        while (IsBarPixel(x0 - 1) && x - x0 < 60) x0--;
        int x1 = x;
        while (IsBarPixel(x1 + 1) && x1 - x < 800) x1++;

        if (x1 - x0 + 1 < 30)
            return null;

        return new BarConfig
        {
            X0 = x0,
            X1 = x1,
            Y = bestRow,
            Channel = channel,
            Threshold = Math.Max(40, bestStrength / 2)
        };
    }

    public static double? MeasurePercent(CapturedFrame? frame, BarConfig? bar)
    {
        if (frame is null || bar is null)
            return null;
        if (bar.X0 < 0 || bar.X1 >= frame.Width || bar.Y < 0 || bar.Y >= frame.Height)
            return null;

        int filled = 0;
        for (int x = bar.X0; x <= bar.X1; x++)
        {
            if (frame.TryGetRgb(x, bar.Y, out var r, out var g, out var b) &&
                Dominance(r, g, b, bar.Channel) >= bar.Threshold)
            {
                filled++;
            }
        }

        return Math.Min(100.0, 100.0 * filled / bar.UsablePixels);
    }

    public static int? ReadBarNumber(CapturedFrame? frame, BarConfig? bar)
    {
        if (frame is null || bar is null)
            return null;

        int x0 = bar.X1 + 3;
        int x1 = Math.Min(frame.Width, bar.X1 + 75);
        int y0 = Math.Max(0, bar.Y - 10);
        int y1 = Math.Min(frame.Height, bar.Y + 7);
        int w = x1 - x0;
        int h = y1 - y0;
        if (w <= 0 || h <= 8)
            return null;

        long? parsed = ReadDigitsCore(frame, x0, y0, w, h, bar.Y - 1.5 - y0, rightAligned: false, maxDigits: 5);
        return parsed is >= 0 and <= 99_999 ? (int)parsed.Value : null;
    }

    /// <summary>
    /// Reads a right-aligned multi-digit integer (such as Experience in the Skills window) from a calibrated rectangle.
    /// Scans glyphs right-to-left, skips thousands separators (',' / '.'), and stops at whitespace/labels on the left.
    /// </summary>
    public static long? ReadNumberInRegion(CapturedFrame? frame, RectConfig? region)
    {
        if (frame is null || region is not { IsValid: true })
            return null;

        int x0 = Math.Clamp(region.X, 0, frame.Width - 1);
        int y0 = Math.Clamp(region.Y, 0, frame.Height - 1);
        int w = Math.Min(region.Width, frame.Width - x0);
        int h = Math.Min(region.Height, frame.Height - y0);
        if (w < 8 || h < 8)
            return null;

        return ReadDigitsCore(frame, x0, y0, w, h, h / 2.0, rightAligned: true, maxDigits: 12);
    }

    private static long? ReadDigitsCore(
        CapturedFrame frame, int x0, int y0, int w, int h, double targetMidY, bool rightAligned, int maxDigits)
    {
        int total = w * h;
        bool[] ink = ArrayPool<bool>.Shared.Rent(total);
        try
        {
            for (int row = 0; row < h; row++)
            {
                int rowOff = row * w;
                for (int col = 0; col < w; col++)
                {
                    ink[rowOff + col] = frame.TryGetRgb(x0 + col, y0 + row, out var r, out var g, out var b)
                                        && IsTextInk(r, g, b);
                }
            }

            // Strip solid vertical panel borders / scrollbars (>=75% of region height) so they don't collapse text bands
            if (h >= 12)
            {
                int borderThreshold = (h * 3) / 4;
                for (int col = 0; col < w; col++)
                {
                    int colInk = 0;
                    for (int row = 0; row < h; row++)
                    {
                        if (ink[row * w + col]) colInk++;
                    }
                    if (colInk >= borderThreshold)
                    {
                        for (int row = 0; row < h; row++)
                            ink[row * w + col] = false;
                    }
                }
            }

            // Find vertical ink band closest to targetMidY (height 7..11 to tolerate comma/letter descenders)
            int bestTop = -1;
            double bestDist = double.MaxValue;
            int bandStart = -1;

            for (int row = 0; row <= h; row++)
            {
                bool any = false;
                if (row < h)
                {
                    int rowOff = row * w;
                    for (int col = 0; col < w; col++)
                    {
                        if (ink[rowOff + col]) { any = true; break; }
                    }
                }

                if (any && bandStart < 0)
                {
                    bandStart = row;
                }
                else if (!any && bandStart >= 0)
                {
                    int bandEnd = row - 1;
                    int len = bandEnd - bandStart + 1;
                    if (len >= 7 && len <= 11 && bandStart + 8 <= h)
                    {
                        double dist = Math.Abs((bandStart + bandEnd) / 2.0 - targetMidY);
                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            bestTop = bandStart;
                        }
                    }
                    bandStart = -1;
                }
            }

            if (bestTop < 0)
                return null;

            return TryExtractFromTopRow(ink, w, bestTop, rightAligned, maxDigits);
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(ink);
        }
    }

    private static long? TryExtractFromTopRow(bool[] ink, int w, int top, bool rightAligned, int maxDigits)
    {
        Span<(int Start, int End)> glyphs = stackalloc (int Start, int End)[64];
        int glyphCount = 0;
        int gStart = -1;

        for (int col = 0; col <= w; col++)
        {
            bool any = false;
            if (col < w)
            {
                for (int r = top; r < top + 8; r++)
                {
                    if (ink[r * w + col]) { any = true; break; }
                }
            }

            if (any && gStart < 0)
            {
                gStart = col;
            }
            else if (!any && gStart >= 0)
            {
                if (glyphCount < glyphs.Length)
                    glyphs[glyphCount++] = (gStart, col - 1);
                gStart = -1;
            }
        }

        if (glyphCount == 0)
            return null;

        Span<char> buffer = stackalloc char[16];
        int count = 0;

        if (!rightAligned)
        {
            for (int i = 0; i < glyphCount; i++)
            {
                var (gs, ge) = glyphs[i];
                char? d = RecognizeGlyph(ink, w, top, gs, ge - gs + 1);
                if (d is null || count >= maxDigits)
                    return null;
                buffer[count++] = d.Value;
            }
            return ParseLong(buffer[..count]);
        }

        // Right-aligned scan (for Skills Experience): scan from rightmost glyph leftward
        int lastDigitLeftEdge = -1;
        for (int i = glyphCount - 1; i >= 0; i--)
        {
            var (gs, ge) = glyphs[i];
            int gw = ge - gs + 1;

            if (lastDigitLeftEdge >= 0)
            {
                int gap = lastDigitLeftEdge - ge - 1;
                // Stop if we hit the wide whitespace separating "Experience" label from the right-aligned number
                if (gap > 6)
                    break;
            }

            // Narrow 1-2px glyph (comma ',' or dot '.' thousands separator, or border noise)
            if (gw <= 2)
            {
                if (count > 0)
                    lastDigitLeftEdge = gs;
                continue;
            }

            char? d = RecognizeGlyph(ink, w, top, gs, gw);
            if (d is null)
            {
                if (count > 0) break;
                continue;
            }

            if (count >= maxDigits)
                return null;

            buffer[count++] = d.Value;
            lastDigitLeftEdge = gs;
        }

        if (count == 0)
            return null;

        buffer[..count].Reverse();
        return ParseLong(buffer[..count]);
    }

    private static char? RecognizeGlyph(bool[] ink, int stride, int top, int gs, int gw)
    {
        char? best = null;
        int bestDiff = 99;

        foreach (var (digit, template) in DigitTemplates)
        {
            int tplW = template[0].Length;
            if (Math.Abs(tplW - gw) > 1)
                continue;

            int width = Math.Max(tplW, gw);
            int diff = 0;
            for (int r = 0; r < 8; r++)
            {
                string lm = template[r];
                int rowOff = (top + r) * stride + gs;
                for (int c = 0; c < width; c++)
                {
                    bool a = c < lm.Length && lm[c] == '#';
                    bool b = c < gw && ink[rowOff + c];
                    if (a != b) diff++;
                }
            }

            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = digit;
            }
        }

        return bestDiff <= 3 ? best : null;
    }

    private static long? ParseLong(ReadOnlySpan<char> chars)
    {
        if (chars.IsEmpty) return null;
        return long.TryParse(chars, out long v) ? v : null;
    }
}
