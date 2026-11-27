using System.Text.Json;
using Tibiantislyzer.Models;

namespace Tibiantislyzer.Data;

/// <summary>
/// Built-in Tibia 7.4 / Tibiantis database of items, rune spell words, NPC values, and classic hunting creatures.
/// Supports user overrides in custom_prices.json for Tibiantis player market values.
/// </summary>
public sealed class Tibia74Database
{
    private readonly object _priceLock = new();
    private readonly Dictionary<string, ItemInfo> _itemsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _runeBySpellWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["adura vita"] = "ultimate healing rune",
        ["adura gran"] = "intense healing rune",
        ["adori gran"] = "heavy magic missile rune",
        ["adori"] = "light magic missile rune",
        ["adori gran flam"] = "great fireball rune",
        ["adori flam"] = "fireball rune",
        ["adori vita vis"] = "sudden death rune",
        ["adevo mas hur"] = "explosion rune",
        ["adevo grav vita"] = "magic wall rune",
        ["adevo mas vis"] = "energy bomb rune",
        ["adevo mas flam"] = "fire bomb rune",
        ["adevo res pox"] = "antidote rune",
    };
    private readonly Dictionary<string, int> _customPrices = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _customPricesPath;

    public IReadOnlyList<ItemInfo> AllItems { get; }
    public IReadOnlyList<CreatureInfo> AllCreatures { get; }

    public Tibia74Database(string baseDir)
    {
        _customPricesPath = Path.Combine(baseDir, "custom_prices.json");
        AllItems = BuildItems();
        AllCreatures = BuildCreatures();

        foreach (var item in AllItems)
        {
            _itemsByName[item.Name] = item;
            if (item.Aliases is not null)
            {
                foreach (var alias in item.Aliases)
                    _itemsByName[alias] = item;
            }
        }

        LoadCustomPrices();
    }

    public ItemInfo? FindRuneBySpellWords(string spellWords)
    {
        string clean = spellWords.Trim();
        return _runeBySpellWords.TryGetValue(clean, out var itemName) ? FindItem(itemName) : null;
    }

    public ItemInfo? FindItem(string rawName)
    {
        var key = NormalizeItemName(rawName);
        if (_itemsByName.TryGetValue(key, out var exact))
            return exact;

        if (key.EndsWith("ies", StringComparison.OrdinalIgnoreCase) && key.Length > 4)
        {
            var singularY = key[..^3] + "y";
            if (_itemsByName.TryGetValue(singularY, out var foundY))
                return foundY;
        }
        if (key.EndsWith("es", StringComparison.OrdinalIgnoreCase) && key.Length > 3)
        {
            var singularEs = key[..^2];
            if (_itemsByName.TryGetValue(singularEs, out var foundEs))
                return foundEs;
        }
        if (key.EndsWith("s", StringComparison.OrdinalIgnoreCase) && key.Length > 2)
        {
            var singular = key[..^1];
            if (_itemsByName.TryGetValue(singular, out var foundS))
                return foundS;
        }

        return null;
    }

    public int GetItemPrice(string rawName)
    {
        var item = FindItem(rawName);
        var canonical = item?.Name ?? NormalizeItemName(rawName);
        lock (_priceLock)
        {
            if (_customPrices.TryGetValue(canonical, out int custom))
                return custom;
        }
        return item?.NpcValueGp ?? 0;
    }

    public bool IsRareItem(string rawName, int minRareGp)
    {
        var item = FindItem(rawName);
        if (item?.IsRare == true) return true;
        return GetItemPrice(rawName) >= minRareGp;
    }

    public void SetCustomPrice(string itemName, int priceGp)
    {
        var canonical = FindItem(itemName)?.Name ?? NormalizeItemName(itemName);
        lock (_priceLock)
        {
            _customPrices[canonical] = Math.Max(0, priceGp);
            SaveCustomPricesUnsafe();
        }
    }

    public IReadOnlyList<ItemInfo> SearchItems(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return AllItems;
        return AllItems
            .Where(i => i.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || i.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || i.NpcBuyer.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public IReadOnlyList<CreatureInfo> SearchCreatures(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return AllCreatures;
        return AllCreatures
            .Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || c.Locations.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || c.NotableLoot.Any(l => l.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>
    /// Describes classic 7.4 creature(s) matching an exact Experience delta (handles shared XP values like 900 -> Giant Spider / Banshee).
    /// </summary>
    public string? DescribeCreaturesByExp(long expDelta)
    {
        if (expDelta <= 0) return null;
        var matches = AllCreatures.Where(c => c.Exp == expDelta).Select(c => c.Name).ToList();
        return matches.Count switch
        {
            0 => null,
            1 => matches[0],
            _ => string.Join(" / ", matches)
        };
    }

    public static string NormalizeItemName(string raw)
    {
        var s = raw.Trim().TrimEnd('.', ',', ';', '!');
        if (s.StartsWith("an ", StringComparison.OrdinalIgnoreCase)) s = s[3..];
        else if (s.StartsWith("a ", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return s.Trim();
    }

    private void LoadCustomPrices()
    {
        try
        {
            if (!File.Exists(_customPricesPath)) return;
            var loaded = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(_customPricesPath));
            if (loaded is null) return;
            lock (_priceLock)
            {
                foreach (var (k, v) in loaded)
                    _customPrices[k] = v;
            }
        }
        catch { }
    }

    private void SaveCustomPricesUnsafe()
    {
        try
        {
            File.WriteAllText(_customPricesPath,
                JsonSerializer.Serialize(_customPrices, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static List<ItemInfo> BuildItems() =>
    [
        // Currency & Gems (Authentic 7.4)
        new("gold coin", 1, "Currency", "Currency", 0.1, false, ["gp", "gold"]),
        new("platinum coin", 100, "Currency", "Currency", 0.1, false),
        new("crystal coin", 10000, "Currency", "Currency", 0.1, true),
        new("small diamond", 300, "Jeweler", "Gem", 0.1),
        new("small sapphire", 250, "Jeweler", "Gem", 0.1),
        new("small ruby", 250, "Jeweler", "Gem", 0.1),
        new("small emerald", 250, "Jeweler", "Gem", 0.1),
        new("small amethyst", 200, "Jeweler", "Gem", 0.1),
        new("white pearl", 160, "Jeweler", "Gem", 0.2),
        new("black pearl", 280, "Jeweler", "Gem", 0.2),
        new("scarab coin", 100, "Jeweler / Player", "Gem", 0.1),
        new("talon", 320, "Jeweler", "Gem", 0.2),

        // Classic 7.4 Weapons
        new("short sword", 10, "Sam / Hardek", "Weapon", 35.0),
        new("mace", 30, "Sam / Rowenna", "Weapon", 38.0),
        new("sword", 25, "Sam / Rowenna", "Weapon", 35.0),
        new("longsword", 51, "Sam / Hardek", "Weapon", 42.0),
        new("crowbar", 50, "Beatrice / Sam", "Weapon", 21.0),
        new("broad sword", 500, "Nah'Bob (Blue Djinn)", "Weapon", 52.5, false, ["broadsword"]),
        new("two handed sword", 450, "Sam / Rowenna", "Weapon", 70.0),
        new("battle axe", 80, "Sam / Rowenna", "Weapon", 50.0),
        new("double axe", 260, "Sam / Uzgod", "Weapon", 70.0),
        new("halberd", 400, "Sam / Rowenna", "Weapon", 90.0),
        new("battle hammer", 120, "Sam / Uzgod", "Weapon", 68.0),
        new("morning star", 100, "Sam / Uzgod", "Weapon", 54.0),
        new("daramian mace", 110, "Alesar (Green Djinn)", "Weapon", 68.0),
        new("clerical mace", 170, "Alesar (Green Djinn)", "Weapon", 58.0),
        new("daramian waraxe", 1000, "Alesar (Green Djinn)", "Weapon", 52.5, true),
        new("war hammer", 1200, "Nah'Bob (Blue Djinn)", "Weapon", 85.0, true),
        new("dragon hammer", 2000, "Alesar (Green Djinn)", "Weapon", 97.0, true),
        new("knight axe", 2000, "Alesar (Green Djinn)", "Weapon", 59.0, true),
        new("fire axe", 8000, "Nah'Bob (Blue Djinn)", "Weapon", 40.0, true),
        new("fire sword", 4000, "Nah'Bob (Blue Djinn)", "Weapon", 23.0, true),
        new("bright sword", 6000, "Player", "Weapon", 29.0, true),
        new("dragon lance", 9000, "Alesar (Green Djinn)", "Weapon", 67.0, true),
        new("giant sword", 17000, "Alesar (Green Djinn)", "Weapon", 180.0, true),
        new("skull staff", 6000, "Alesar (Green Djinn)", "Weapon", 17.0, true),
        new("ice rapier", 1000, "Nah'Bob (Blue Djinn)", "Weapon", 15.0, true),
        new("serpent sword", 900, "Alesar (Green Djinn)", "Weapon", 41.0),
        new("spike sword", 1000, "Nah'Bob (Blue Djinn)", "Weapon", 50.0),
        new("obsidian lance", 500, "Nah'Bob (Blue Djinn)", "Weapon", 80.0),
        new("crossbow", 160, "Fibula / Tim", "Distance", 40.0),
        new("bow", 130, "Fibula / Tim", "Distance", 31.0),

        // Armors
        new("chain armor", 70, "Sam / Hardek", "Armor", 100.0),
        new("scale armor", 75, "H.L. / Rowenna", "Armor", 105.0),
        new("brass armor", 150, "Sam / Hardek", "Armor", 80.0),
        new("plate armor", 400, "Sam / Hardek", "Armor", 120.0),
        new("dark armor", 400, "Alesar (Green Djinn)", "Armor", 120.0),
        new("noble armor", 900, "Nah'Bob (Blue Djinn)", "Armor", 120.0),
        new("knight armor", 5000, "Alesar (Green Djinn)", "Armor", 120.0, true),
        new("crown armor", 12000, "Nah'Bob (Blue Djinn)", "Armor", 99.0, true),
        new("blue robe", 10000, "Nah'Bob (Blue Djinn)", "Armor", 22.0, true),
        new("red robe", 10000, "Player", "Armor", 26.0, true),
        new("golden armor", 20000, "Player / Rudolf", "Armor", 80.0, true),
        new("dragon scale mail", 40000, "Player", "Armor", 114.0, true),
        new("magic plate armor", 90000, "Player", "Armor", 85.0, true),

        // Legs
        new("chain legs", 25, "Sam", "Legs", 35.0),
        new("brass legs", 49, "Sam / Hardek", "Legs", 38.0),
        new("plate legs", 115, "Sam / Hardek", "Legs", 50.0),
        new("knight legs", 5000, "Alesar (Green Djinn)", "Legs", 70.0, true),
        new("crown legs", 12000, "Nah'Bob (Blue Djinn)", "Legs", 65.0, true),
        new("golden legs", 50000, "Player", "Legs", 56.0, true),

        // Helmets
        new("mystic turban", 150, "Nah'Bob (Blue Djinn)", "Helmet", 8.5),
        new("viking helmet", 66, "Sam / Hardek", "Helmet", 39.0),
        new("soldier helmet", 16, "Sam", "Helmet", 32.0),
        new("iron helmet", 150, "Sam / Hardek", "Helmet", 30.0),
        new("steel helmet", 293, "Sam / Hardek", "Helmet", 46.0),
        new("dark helmet", 250, "Alesar (Green Djinn)", "Helmet", 46.0),
        new("strange helmet", 500, "Alesar (Green Djinn)", "Helmet", 46.0),
        new("warrior helmet", 5000, "Alesar (Green Djinn)", "Helmet", 68.0, true),
        new("crown helmet", 2500, "Nah'Bob (Blue Djinn)", "Helmet", 29.5, true),
        new("crusader helmet", 6000, "Nah'Bob (Blue Djinn)", "Helmet", 52.0, true),
        new("royal helmet", 30000, "Nah'Bob (Blue Djinn)", "Helmet", 48.0, true),
        new("devil helmet", 1000, "Player", "Helmet", 50.0, true),

        // Shields
        new("plate shield", 45, "Sam / Hardek", "Shield", 65.0),
        new("copper shield", 50, "Sam", "Shield", 63.0),
        new("dwarven shield", 100, "Sam / Uzgod", "Shield", 55.0),
        new("steel shield", 80, "Sam", "Shield", 69.0),
        new("battle shield", 95, "Sam / Hardek", "Shield", 62.0),
        new("black shield", 800, "Alesar (Green Djinn)", "Shield", 42.0),
        new("ancient shield", 900, "Alesar (Green Djinn)", "Shield", 61.0),
        new("scarab shield", 2000, "Player", "Shield", 47.0, true),
        new("beholder shield", 1200, "Nah'Bob (Blue Djinn)", "Shield", 47.0, true),
        new("guardian shield", 2000, "Nah'Bob (Blue Djinn)", "Shield", 55.0, true),
        new("dragon shield", 4000, "Nah'Bob (Blue Djinn)", "Shield", 60.0, true),
        new("tower shield", 8000, "Alesar (Green Djinn)", "Shield", 82.0, true),
        new("crown shield", 8000, "Nah'Bob (Blue Djinn)", "Shield", 62.0, true),
        new("vampire shield", 15000, "Alesar (Green Djinn)", "Shield", 38.0, true),
        new("medusa shield", 9000, "Nah'Bob (Blue Djinn)", "Shield", 58.0, true),
        new("demon shield", 30000, "Player / Djinn", "Shield", 26.0, true),
        new("mastermind shield", 50000, "Player", "Shield", 57.0, true),

        // Boots, Rings, Amulets & Misc
        new("boots of haste", 30000, "Nah'Bob (Blue Djinn)", "Boots", 7.5, true),
        new("steel boots", 30000, "Player", "Boots", 29.0, true),
        new("platinum amulet", 2500, "Player", "Amulet", 6.0, true),
        new("ruby necklace", 2000, "Jeweler", "Amulet", 5.7, true),
        new("scarab amulet", 200, "Player", "Amulet", 7.7),
        new("stone skin amulet", 3000, "Haroun (500) / Player", "Amulet", 7.5, true),
        new("strange talisman", 30, "Haroun", "Amulet", 2.9),
        new("dragon necklace", 100, "Haroun", "Amulet", 6.3),
        new("elven amulet", 100, "Haroun", "Amulet", 2.7),
        new("mysterious fetish", 50, "Haroun", "Misc", 4.9),
        new("ring of the sky", 30000, "Player", "Ring", 0.4, true),
        new("might ring", 250, "Yaman / Player", "Ring", 1.0, true),
        new("energy ring", 100, "Yaman / Player", "Ring", 0.8),
        new("time ring", 100, "Yaman / Player", "Ring", 0.9),
        new("life ring", 50, "Yaman / Player", "Ring", 0.8),
        new("ring of healing", 100, "Yaman / Player", "Ring", 0.8),
        new("stealth ring", 200, "Haroun / Player", "Ring", 1.0),
        new("dwarven ring", 100, "Yaman / Player", "Ring", 1.1),
        new("axe ring", 100, "Haroun / Player", "Ring", 0.9),
        new("sword ring", 100, "Haroun / Player", "Ring", 0.9),
        new("club ring", 100, "Haroun / Player", "Ring", 0.9),
        new("wedding ring", 100, "Jeweler", "Ring", 0.4),

        // Supplies & Runes (7.4 reference costs per rune/fluid)
        new("mana fluid", 55, "Magic Shop", "Supply", 1.8),
        new("life fluid", 60, "Magic Shop", "Supply", 1.8),
        new("ultimate healing rune", 150, "Player (~3k BP)", "Rune", 1.2, false, ["uh"]),
        new("intense healing rune", 75, "Player (~1.5k BP)", "Rune", 1.2, false, ["ih"]),
        new("heavy magic missile rune", 60, "Player (~1.2k BP)", "Rune", 1.2, false, ["hmm"]),
        new("light magic missile rune", 25, "Player (~500 gp BP)", "Rune", 1.2, false, ["lmm"]),
        new("great fireball rune", 150, "Player (~3k BP)", "Rune", 1.2, false, ["gfb"]),
        new("fireball rune", 60, "Player", "Rune", 1.2),
        new("sudden death rune", 225, "Player (~4.5k BP)", "Rune", 1.2, false, ["sd"]),
        new("explosion rune", 175, "Player (~3.5k BP)", "Rune", 1.2, false, ["explo"]),
        new("magic wall rune", 175, "Player (~3.5k BP)", "Rune", 1.2, false, ["mwall"]),
        new("energy bomb rune", 160, "Player", "Rune", 1.2),
        new("fire bomb rune", 120, "Player", "Rune", 1.2),
        new("antidote rune", 40, "Player", "Rune", 1.2),
        new("blank rune", 10, "Magic Shop", "Rune", 1.2),
        new("bolt", 3, "Distance Shop", "Ammo", 0.8),
        new("arrow", 2, "Distance Shop", "Ammo", 0.7),
        new("power bolt", 7, "Player", "Ammo", 0.9),
        new("burst arrow", 15, "Player", "Ammo", 0.9),

        // Food
        new("ham", 8, "Food", "Food", 20.0),
        new("dragon ham", 25, "Food", "Food", 30.0),
        new("meat", 5, "Food", "Food", 13.0),
        new("white mushroom", 6, "Food", "Food", 0.4),
        new("brown mushroom", 10, "Food", "Food", 0.2),
    ];

    private static List<CreatureInfo> BuildCreatures() =>
    [
        new("Rotworm", 65, 40, null, 305, "None", "Darashia, Fibula, Venore, Edron", ["gold coin", "mace", "sword", "meat", "ham"]),
        new("Larva", 70, 44, 355, 355, "Poison", "Ankrahmun Caves", ["gold coin", "meat"]),
        new("Dwarf Soldier", 135, 70, 360, 360, "Poison", "Kazordoon Mines", ["gold coin", "crossbow", "dwarven shield", "battle axe", "soldier helmet", "bolt"]),
        new("Minotaur Guard", 185, 160, 550, 550, "None", "Mintwallin, Darashia, Folda", ["gold coin", "chain armor", "battle shield", "double axe", "brass armor"]),
        new("Cyclops", 260, 150, 490, 490, "None", "Mount Sternum, Cyclopolis, POH", ["gold coin", "halberd", "battle shield", "plate shield", "dark helmet", "club ring"]),
        new("Dwarf Guard", 245, 165, null, 650, "Poison, Invisibility", "Kazordoon Mines (Labirinto, Crus, Hell)", ["gold coin", "battle hammer", "double axe", "steel helmet", "scale armor", "battle shield", "small amethyst"]),
        new("Scarab", 320, 120, 395, 395, "Poison", "Ankrahmun Caves (-2/-3)", ["gold coin", "scarab coin", "small emerald", "small amethyst", "daramian mace"]),
        new("Orc Berserker", 210, 195, 590, 590, "None", "Orc Fortress, Edron Orc Cave", ["gold coin", "halberd", "battle axe", "chain armor", "ham"]),
        new("Orc Leader", 450, 270, 640, 640, "Fire, Invisibility", "Orc Fortress", ["gold coin", "broad sword", "longsword", "plate armor", "plate legs", "warrior helmet", "sword ring"]),
        new("Demon Skeleton", 400, 240, 620, null, "Fire, Poison, Life Drain", "Ghostlands, Drefia, Tombs, Hellgate", ["gold coin", "guardian shield", "battle hammer", "battle shield", "iron helmet", "mysterious fetish"]),
        new("Vampire", 450, 290, null, null, "Poison, Life Drain, Invisibility", "Vampire Hell (Drefia), Tombs, Edron", ["gold coin", "vampire shield", "spike sword", "strange helmet", "black pearl", "ice rapier"]),
        new("Necromancer", 580, 580, null, null, "Poison, Invisibility", "Drefia, Tombs", ["gold coin", "boots of haste", "skull staff", "clerical mace", "mystic turban", "short sword"]),
        new("Dragon", 1000, 700, null, null, "Fire, Poison, Invisibility", "Venore D-Lair, Edron D-Lair, Ankrahmun", ["gold coin", "dragon shield", "dragon hammer", "serpent sword", "broad sword", "plate legs", "steel shield", "dragon ham"]),
        new("Ancient Scarab", 1000, 720, null, null, "Poison, Paralyze, Invisibility", "Ankrahmun Caves (-4)", ["gold coin", "scarab coin", "plate armor", "daramian waraxe", "scarab amulet", "scarab shield", "small emerald", "small amethyst"]),
        new("Giant Spider", 1300, 900, null, null, "Poison, Invisibility", "POH, Darashia, Edron, Ghostlands", ["gold coin", "knight armor", "knight legs", "plate armor", "time ring", "platinum amulet", "steel helmet"]),
        new("Hero", 1400, 1200, null, null, "Fire, Energy, Poison, Invisibility", "Edron Hero Cave", ["gold coin", "crown armor", "crown legs", "crown shield", "crown helmet", "fire sword", "war hammer", "might ring", "wedding ring"]),
        new("Dragon Lord", 1900, 2100, null, null, "Fire, Poison, Invisibility", "Venore D-Lair, Edron D-Lair, Demona, POI", ["gold coin", "dragon scale mail", "royal helmet", "tower shield", "fire sword", "strange helmet", "dragon ham", "energy ring"]),
        new("Black Knight", 1800, 1600, null, null, "Fire, Energy, Poison, Invisibility", "Black Knight Villa (Venore)", ["gold coin", "boots of haste", "dragon lance", "knight armor", "knight legs", "knight axe", "warrior helmet", "ruby necklace"]),
        new("Banshee", 1000, 900, null, null, "Fire, Poison, Life Drain, Invisibility", "Ghostlands, Banshee Quest", ["gold coin", "blue robe", "red robe", "stone skin amulet", "ring of healing", "white pearl", "black pearl"]),
        new("Behemoth", 4000, 2500, null, null, "Fire, Energy, Poison, Invisibility", "Cyclopolis (Edron)", ["gold coin", "steel boots", "giant sword", "crowbar", "double axe", "plate armor", "dark armor", "small amethyst"]),
        new("Warlock", 3200, 4000, null, null, "Fire, Energy, Poison, Invisibility", "Demona, Edron Hero Cave", ["gold coin", "golden armor", "blue robe", "skull staff", "ring of the sky", "stone skin amulet", "talon", "small sapphire"]),
        new("Demon", 8200, 6000, null, null, "Fire, Energy, Poison, Invisibility", "Edron Demon Hell, Parchment, Annihilator", ["gold coin", "magic plate armor", "mastermind shield", "golden legs", "demon shield", "giant sword", "fire axe", "platinum coin", "might ring", "talon"])
    ];
}
