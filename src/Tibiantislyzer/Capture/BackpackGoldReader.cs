using Tibiantislyzer.Models;

namespace Tibiantislyzer.Capture;

public sealed record GoldScanResult(int TotalGoldGp, int GoldSlotsFound);

/// <summary>
/// Passively scans an open Tibia 7.72 Backpack region to detect Gold Coin stacks and read their exact stack counts (1..100).
/// Works by locating the recessed 32x32 container slots, identifying gold coin sprites by their unmistakable warm-gold
/// pixel signature, and reading the stack count digits in the bottom-right corner using BarReader's pixel-exact templates.
/// </summary>
public static class BackpackGoldReader
{
    private const int SlotSize = 32;
    private const int GridPitch = 37; // 32px slot + 5px frame/gap in classic 7.72 containers (also supports 36px)

    public static GoldScanResult? ScanGold(CapturedFrame? frame, RectConfig? region)
    {
        if (frame is null || region is not { IsValid: true })
            return null;

        int x0 = Math.Clamp(region.X, 0, frame.Width - 1);
        int y0 = Math.Clamp(region.Y, 0, frame.Height - 1);
        int w = Math.Min(region.Width, frame.Width - x0);
        int h = Math.Min(region.Height, frame.Height - y0);
        if (w < SlotSize || h < SlotSize)
            return null;

        var slots = FindContainerSlots(frame, x0, y0, w, h);
        if (slots.Count == 0)
            return null;

        int totalGold = 0;
        int goldSlots = 0;

        foreach (var (sx, sy) in slots)
        {
            if (!LooksLikeGoldCoinSlot(frame, sx, sy, out int goldPixels))
                continue;

            // Read stack count digits in the bottom area of the 32x32 slot (digits sit at y+20..y+31, right-aligned)
            var countRect = new RectConfig
            {
                X = sx,
                Y = sy + 18,
                Width = SlotSize,
                Height = 14
            };
            long? stackCount = BarReader.ReadNumberInRegion(frame, countRect);

            if (stackCount is >= 1 and <= 100)
            {
                totalGold += (int)stackCount.Value;
                goldSlots++;
            }
            else if (goldPixels >= 24 && goldPixels <= 140)
            {
                // Single gold coin (no stack number drawn when quantity == 1)
                totalGold += 1;
                goldSlots++;
            }
        }

        return new GoldScanResult(totalGold, goldSlots);
    }

    /// <summary>
    /// Locates 32x32 container slot origins inside the calibrated region by detecting the recessed dark top-left
    /// slot border (dark horizontal & vertical 1px line at the top/left edges of each slot).
    /// Falls back to a regular 4-column grid if borders are clipped by the user's selection.
    /// </summary>
    private static List<(int X, int Y)> FindContainerSlots(CapturedFrame frame, int x0, int y0, int w, int h)
    {
        var colStarts = new List<int>();
        var rowStarts = new List<int>();

        // Detect top-left recessed border corners: a dark horizontal run (>=24px dark) immediately above lighter interior
        for (int y = y0; y <= y0 + h - SlotSize; y++)
        {
            int darkRuns = 0;
            for (int x = x0; x <= x0 + w - SlotSize; x++)
            {
                if (IsDarkBorder(frame, x, y) && IsDarkBorder(frame, x + 10, y) && IsDarkBorder(frame, x + 22, y) &&
                    IsDarkBorder(frame, x, y + 10) && IsDarkBorder(frame, x, y + 22) &&
                    IsLightBevel(frame, x + SlotSize + 1, y + 16))
                {
                    if (colStarts.All(cx => Math.Abs(cx - (x + 1)) >= 30))
                        colStarts.Add(x + 1);
                    darkRuns++;
                }
            }
            if (darkRuns > 0 && rowStarts.All(ry => Math.Abs(ry - (y + 1)) >= 30))
                rowStarts.Add(y + 1);
        }

        var slots = new List<(int X, int Y)>();
        if (colStarts.Count > 0 && rowStarts.Count > 0)
        {
            colStarts.Sort();
            rowStarts.Sort();
            foreach (int sy in rowStarts)
            {
                foreach (int sx in colStarts)
                {
                    if (sx + SlotSize <= x0 + w && sy + SlotSize <= y0 + h)
                        slots.Add((sx, sy));
                }
            }
            return slots;
        }

        // Fallback: regular grid stepping across the selected backpack interior
        for (int sy = y0 + 2; sy + SlotSize <= y0 + h; sy += GridPitch)
        {
            for (int sx = x0 + 2; sx + SlotSize <= x0 + w; sx += GridPitch)
                slots.Add((sx, sy));
        }
        return slots;
    }

    private static bool IsDarkBorder(CapturedFrame frame, int x, int y) =>
        frame.TryGetRgb(x, y, out var r, out var g, out var b) && r <= 48 && g <= 48 && b <= 48;

    private static bool IsLightBevel(CapturedFrame frame, int x, int y) =>
        frame.TryGetRgb(x, y, out var r, out var g, out var b) && r >= 95 && g >= 95 && b >= 95;

    /// <summary>
    /// Checks whether a 32x32 slot contains Tibia 7.72 Gold Coins (rich golden-yellow pixels, minimal blue/cyan/green/pure-red).
    /// </summary>
    private static bool LooksLikeGoldCoinSlot(CapturedFrame frame, int sx, int sy, out int goldPixels)
    {
        goldPixels = 0;
        int nonGoldColorPixels = 0;

        for (int dy = 2; dy < SlotSize - 2; dy++)
        {
            for (int dx = 2; dx < SlotSize - 2; dx++)
            {
                if (!frame.TryGetRgb(sx + dx, sy + dy, out var r, out var g, out var b))
                    continue;

                // Ignore neutral gray slot background, black outlines, and white stack digits
                int chroma = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                if (chroma < 28)
                    continue;

                // Gold coin palette in classic Tibia: warm yellow/gold/amber (R > G > B, strong R-B contrast)
                if (r >= 150 && g >= 110 && b <= 95 && (r - b) >= 80 && r >= g - 12 && (r - g) <= 85)
                {
                    goldPixels++;
                }
                else if (b > r + 20 || g > r + 25 || (r > 150 && g < 85 && b < 85))
                {
                    // Blue, green, cyan, or strong red (e.g. potion, emerald, ruby, shield, armor) -> not gold coins
                    nonGoldColorPixels++;
                }
            }
        }

        return goldPixels >= 24 && nonGoldColorPixels <= 14;
    }
}
