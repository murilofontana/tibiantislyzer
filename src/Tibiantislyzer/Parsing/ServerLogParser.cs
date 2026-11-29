using System.Text.RegularExpressions;
using Tibiantislyzer.Data;

namespace Tibiantislyzer.Parsing;

public abstract record ParsedLogEvent(string RawLine);
public sealed record ExpEvent(string RawLine, int Exp) : ParsedLogEvent(RawLine);
public sealed record LootEvent(string RawLine, string Creature, List<(string ItemName, int Quantity, int UnitPriceGp)> Items) : ParsedLogEvent(RawLine);
public sealed record LookItemEvent(string RawLine, string ItemName, int Quantity, int UnitPriceGp, string NpcBuyer, double WeightOz, bool IsKnownItem) : ParsedLogEvent(RawLine);
public sealed record AdvancementEvent(string RawLine, string Kind, int? NewValue, string Summary) : ParsedLogEvent(RawLine);
public sealed record DamageTakenEvent(string RawLine, int Damage, string? Source) : ParsedLogEvent(RawLine);
public sealed record SupplyUsedEvent(string RawLine, string SupplyName, int CostGp) : ParsedLogEvent(RawLine);
public sealed record SpellCastEvent(string RawLine, string SpellWords) : ParsedLogEvent(RawLine);
public sealed record RingLookDurationEvent(string RawLine, string RingName, TimeSpan Remaining) : ParsedLogEvent(RawLine);

/// <summary>
/// Parses Tibia 7.4 / Tibiantis Server Log lines with tolerance for minor OCR artifacts.
/// </summary>
public sealed class ServerLogParser
{
    private static readonly Regex ExpRegex = new(
        @"You\s+gained\s+([0-9OlI,.\s]+)\s+experience\s+points?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LootRegex = new(
        @"Loot\s+of\s+(?:an?\s+)?([^:]+?)\s*:\s*(.+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LevelAdvRegex = new(
        @"You\s+advanced\s+from\s+Level\s+(\d+)\s+to\s+Level\s+(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MagicAdvRegex = new(
        @"You\s+advanced\s+to\s+magic\s+level\s+(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SkillAdvRegex = new(
        @"You\s+advanced\s+in\s+([a-zA-Z\s]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DamageRegex = new(
        @"You\s+lose\s+([0-9OlI]+)\s+hitpoints?(?:\s+due\s+to\s+an\s+attack\s+by\s+(?:an?\s+)?([^\.]+))?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SupplyRegex = new(
        @"Using\s+(?:one\s+of\s+\d+|the\s+last)\s+([^\.]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex RuneLookRegex = new(
        @"You\s+see\s+a\s+spell\s+rune\b[^""']*?[""']([a-zA-Z\s]+?)[""']-spell(?:\s*\((\d+)x\))?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex RingDurationRegex = new(
        @"You\s+see\s+(?:an?\s+)?([a-zA-Z\s]+?ring(?:\s+of\s+healing)?)\b.*?(?:has\s+(\d+)\s+minutes?\s+left|is\s+brand-new)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SpellCastRegex = new(
        @"\b(utevo\s+vis\s+lux|utevo\s+gran\s+lux|utevo\s+lux|utamo\s+vita|utana\s+vid|utani\s+gran\s+hur|utani\s+hur)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LookRegex = new(
        @"You\s+see\s+(?:(\d+)\s+|an?\s+)?([^\(\.\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex QtyItemRegex = new(
        @"^(?:(\d+)\s+|an?\s+)?(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly Tibia74Database _db;

    public ServerLogParser(Tibia74Database db)
    {
        _db = db;
    }

    public ParsedLogEvent? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;

        // Strip optional leading timestamp e.g. "14:22 "
        string clean = Regex.Replace(line.Trim(), @"^\d{1,2}:\d{2}\s+", "");

        var expMatch = ExpRegex.Match(clean);
        if (expMatch.Success && TryParseOcrInt(expMatch.Groups[1].Value, out int exp) && exp is > 0 and < 500_000)
            return new ExpEvent(clean, exp);

        var lootMatch = LootRegex.Match(clean);
        if (lootMatch.Success)
        {
            string creature = NormalizeCreatureName(lootMatch.Groups[1].Value);
            string body = lootMatch.Groups[2].Value.Trim().TrimEnd('.');
            var items = new List<(string ItemName, int Quantity, int UnitPriceGp)>();

            if (!body.Equals("nothing", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var part in body.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var m = QtyItemRegex.Match(part);
                    if (!m.Success) continue;

                    int qty = 1;
                    if (m.Groups[1].Success && int.TryParse(m.Groups[1].Value, out int parsedQty))
                        qty = Math.Clamp(parsedQty, 1, 10000);

                    string rawItem = Tibia74Database.NormalizeItemName(m.Groups[2].Value);
                    if (rawItem.Length < 2) continue;

                    var known = _db.FindItem(rawItem);
                    string canonical = known?.Name ?? rawItem.ToLowerInvariant();
                    int price = _db.GetItemPrice(canonical);
                    items.Add((canonical, qty, price));
                }
            }

            return new LootEvent(clean, creature, items);
        }

        var lvlMatch = LevelAdvRegex.Match(clean);
        if (lvlMatch.Success && int.TryParse(lvlMatch.Groups[2].Value, out int newLvl))
            return new AdvancementEvent(clean, "Level", newLvl, $"Level Up! Você avançou para o Level {newLvl}!");

        var mlMatch = MagicAdvRegex.Match(clean);
        if (mlMatch.Success && int.TryParse(mlMatch.Groups[1].Value, out int newMl))
            return new AdvancementEvent(clean, "Magic Level", newMl, $"Magic Level {newMl} alcançado!");

        var skillMatch = SkillAdvRegex.Match(clean);
        if (skillMatch.Success)
        {
            string skill = skillMatch.Groups[1].Value.Trim().TrimEnd('.');
            return new AdvancementEvent(clean, "Skill", null, $"Você avançou em {skill}!");
        }

        var dmgMatch = DamageRegex.Match(clean);
        if (dmgMatch.Success && TryParseOcrInt(dmgMatch.Groups[1].Value, out int dmg) && dmg is > 0 and < 50_000)
        {
            string? src = dmgMatch.Groups[2].Success ? dmgMatch.Groups[2].Value.Trim().TrimEnd('.') : null;
            return new DamageTakenEvent(clean, dmg, src);
        }

        var supMatch = SupplyRegex.Match(clean);
        if (supMatch.Success)
        {
            string rawSupply = Tibia74Database.NormalizeItemName(supMatch.Groups[1].Value);
            var item = _db.FindItem(rawSupply);
            string name = item?.Name ?? rawSupply;
            int cost = _db.GetItemPrice(name);
            return new SupplyUsedEvent(clean, name, cost);
        }

        var runeLookMatch = RuneLookRegex.Match(clean);
        if (runeLookMatch.Success)
        {
            var runeItem = _db.FindRuneBySpellWords(runeLookMatch.Groups[1].Value);
            if (runeItem is not null)
            {
                int price = _db.GetItemPrice(runeItem.Name);
                return new LookItemEvent(clean, runeItem.Name, 1, price, runeItem.NpcBuyer, runeItem.WeightOz, true);
            }
        }

        var ringDurMatch = RingDurationRegex.Match(clean);
        if (ringDurMatch.Success)
        {
            string ringName = Tibia74Database.NormalizeItemName(ringDurMatch.Groups[1].Value);
            var preset = Models.TimerTracker.FindPresetByRingName(ringName);
            if (preset is not null)
            {
                TimeSpan rem = ringDurMatch.Groups[2].Success && int.TryParse(ringDurMatch.Groups[2].Value, out int mins) && mins > 0
                    ? TimeSpan.FromMinutes(mins)
                    : TimeSpan.FromSeconds(preset.DurationSeconds);
                return new RingLookDurationEvent(clean, ringName, rem);
            }
        }

        var lookMatch = LookRegex.Match(clean);
        if (lookMatch.Success)
        {
            int qty = 1;
            if (lookMatch.Groups[1].Success && int.TryParse(lookMatch.Groups[1].Value, out int q))
                qty = Math.Clamp(q, 1, 10000);

            string rawItem = Tibia74Database.NormalizeItemName(lookMatch.Groups[2].Value);
            var known = _db.FindItem(rawItem);
            if (known is not null)
            {
                int price = _db.GetItemPrice(known.Name);
                return new LookItemEvent(clean, known.Name, qty, price, known.NpcBuyer, known.WeightOz, true);
            }
        }

        var spellMatch = SpellCastRegex.Match(clean);
        if (spellMatch.Success)
        {
            string normalized = Regex.Replace(spellMatch.Groups[1].Value.Trim().ToLowerInvariant(), @"\s+", " ");
            return new SpellCastEvent(clean, normalized);
        }

        return null;
    }

    private static string NormalizeCreatureName(string raw)
    {
        string s = raw.Trim();
        if (s.Length == 0) return "Unknown";
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    private static bool TryParseOcrInt(string raw, out int value)
    {
        string fixedStr = raw
            .Replace("O", "0", StringComparison.OrdinalIgnoreCase)
            .Replace("l", "1")
            .Replace("I", "1")
            .Replace(",", "")
            .Replace(".", "")
            .Replace(" ", "");
        return int.TryParse(fixedStr, out value);
    }
}
