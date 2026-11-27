using System.Text.Json;

namespace Tibiantislyzer.Models;

public sealed class HuntLogEntry
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public string Kind { get; init; } = "Info";
    public string Text { get; init; } = "";
}

public sealed record HuntSnapshot(
    long Version,
    bool IsRunning,
    bool IsPausedByUser,
    TimeSpan Elapsed,
    long TotalExp,
    double ExpPerHour,
    int TotalKills,
    long TotalLootGp,
    long TotalSuppliesGp,
    long BalanceGp,
    double ProfitPerHour,
    long TotalDamageTaken,
    IReadOnlyList<KeyValuePair<string, int>> LootedItems,
    IReadOnlyList<KeyValuePair<string, int>> KillsByCreature,
    IReadOnlyList<HuntLogEntry> RecentLogs);

public sealed class HuntSession
{
    private readonly object _lock = new();
    private DateTime? _segmentStart;
    private TimeSpan _accumulatedTime = TimeSpan.Zero;
    private bool _pausedByUser;
    private long _version = 1;

    private readonly Dictionary<string, int> _killsByCreature = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _lootedItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _suppliesUsed = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<HuntLogEntry> _recentLogs = new();

    public string Name { get; private set; } = $"Hunt {DateTime.Now:yyyy-MM-dd HH:mm}";
    public DateTime CreatedAt { get; private set; } = DateTime.Now;
    public bool IsRunning { get; private set; }

    public long TotalExp { get; private set; }
    public long TotalLootGp { get; private set; }
    public long ManualSuppliesGp { get; private set; }
    public long AutoSuppliesGp { get; private set; }
    public long TotalDamageTaken { get; private set; }
    public int TotalKills { get; private set; }

    public TimeSpan Elapsed
    {
        get
        {
            lock (_lock)
            {
                return GetElapsedUnsafe();
            }
        }
    }

    public double ExpPerHour
    {
        get
        {
            lock (_lock)
            {
                return GetExpPerHourUnsafe(GetElapsedUnsafe());
            }
        }
    }

    public HuntSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            var elapsed = GetElapsedUnsafe();
            long supplies = ManualSuppliesGp + AutoSuppliesGp;
            long balance = TotalLootGp - supplies;
            double hours = elapsed.TotalHours;
            double xph = GetExpPerHourUnsafe(elapsed);
            double pph = hours >= 1.0 / 3600.0 ? balance / hours : 0;

            return new HuntSnapshot(
                _version,
                IsRunning,
                _pausedByUser,
                elapsed,
                TotalExp,
                xph,
                TotalKills,
                TotalLootGp,
                supplies,
                balance,
                pph,
                TotalDamageTaken,
                _lootedItems.ToList(),
                _killsByCreature.ToList(),
                _recentLogs.TakeLast(40).Reverse().ToList());
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            _pausedByUser = false;
            if (IsRunning) return;
            IsRunning = true;
            _segmentStart = DateTime.UtcNow;
            _version++;
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            _pausedByUser = true;
            if (!IsRunning)
            {
                _version++;
                return;
            }
            if (_segmentStart.HasValue)
                _accumulatedTime += DateTime.UtcNow - _segmentStart.Value;
            _segmentStart = null;
            IsRunning = false;
            _version++;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _accumulatedTime = TimeSpan.Zero;
            _segmentStart = null;
            _pausedByUser = false;
            IsRunning = false;
            CreatedAt = DateTime.Now;
            Name = $"Hunt {DateTime.Now:yyyy-MM-dd HH:mm}";
            TotalExp = 0;
            TotalLootGp = 0;
            ManualSuppliesGp = 0;
            AutoSuppliesGp = 0;
            TotalDamageTaken = 0;
            TotalKills = 0;
            _killsByCreature.Clear();
            _lootedItems.Clear();
            _suppliesUsed.Clear();
            _recentLogs.Clear();
            _version++;
        }
    }

    public void AddManualSupplies(long gp)
    {
        if (gp <= 0) return;
        lock (_lock)
        {
            ManualSuppliesGp += gp;
            AddLogUnsafe("Supply", $"Supplies manual: -{gp:N0} gp");
            _version++;
        }
    }

    public void RecordExp(int exp, string? inferredCreature = null, bool isManualOrSim = false)
    {
        if (exp <= 0) return;
        lock (_lock)
        {
            if (!TryAutoStartUnsafe(isManualOrSim)) return;
            TotalExp += exp;
            if (!string.IsNullOrEmpty(inferredCreature))
            {
                TotalKills++;
                _killsByCreature[inferredCreature] = _killsByCreature.GetValueOrDefault(inferredCreature) + 1;
                AddLogUnsafe("Exp", $"+{exp:N0} XP (~{inferredCreature})");
            }
            else
            {
                AddLogUnsafe("Exp", $"+{exp:N0} XP");
            }
            _version++;
        }
    }

    public void RecordLootItem(string itemName, int qty, int unitPriceGp, string source = "Loot", bool isManualOrSim = false)
    {
        if (qty <= 0 || string.IsNullOrWhiteSpace(itemName)) return;
        lock (_lock)
        {
            if (!TryAutoStartUnsafe(isManualOrSim)) return;
            _lootedItems[itemName] = _lootedItems.GetValueOrDefault(itemName) + qty;
            long totalGp = (long)qty * unitPriceGp;
            TotalLootGp += totalGp;
            string label = qty > 1 ? $"{qty}x {itemName}" : itemName;
            AddLogUnsafe("Loot", $"{source}: {label} ({totalGp:N0} gp)");
            _version++;
        }
    }

    public void RecordKillAndLoot(string creature, IReadOnlyList<(string ItemName, int Quantity, int UnitPriceGp)> items, bool isManualOrSim = false)
    {
        lock (_lock)
        {
            if (!TryAutoStartUnsafe(isManualOrSim)) return;
            TotalKills++;
            _killsByCreature[creature] = _killsByCreature.GetValueOrDefault(creature) + 1;

            long dropGp = 0;
            foreach (var (name, qty, unitGp) in items)
            {
                _lootedItems[name] = _lootedItems.GetValueOrDefault(name) + qty;
                dropGp += (long)qty * unitGp;
            }
            TotalLootGp += dropGp;

            string summary = items.Count == 0
                ? "nothing"
                : string.Join(", ", items.Select(i => i.Quantity > 1 ? $"{i.Quantity}x {i.ItemName}" : i.ItemName));
            AddLogUnsafe("Loot", $"{creature}: {summary} ({dropGp:N0} gp)");
            _version++;
        }
    }

    public void RecordDamageTaken(int dmg, string? source, bool isManualOrSim = false)
    {
        if (dmg <= 0) return;
        lock (_lock)
        {
            if (!TryAutoStartUnsafe(isManualOrSim)) return;
            TotalDamageTaken += dmg;
            AddLogUnsafe("Damage", string.IsNullOrEmpty(source) ? $"-{dmg} HP" : $"-{dmg} HP ({source})");
            _version++;
        }
    }

    public void RecordSupplyUse(string supplyName, int costGp, bool isManualOrSim = false)
    {
        lock (_lock)
        {
            if (!TryAutoStartUnsafe(isManualOrSim)) return;
            _suppliesUsed[supplyName] = _suppliesUsed.GetValueOrDefault(supplyName) + 1;
            AutoSuppliesGp += costGp;
            AddLogUnsafe("Supply", $"Usou {supplyName} (-{costGp} gp)");
            _version++;
        }
    }

    public void RecordAdvancement(string text)
    {
        lock (_lock)
        {
            AddLogUnsafe("Advance", text);
            _version++;
        }
    }

    public void RecalculateLootValue(Func<string, int> priceLookup)
    {
        lock (_lock)
        {
            long sum = 0;
            foreach (var (item, qty) in _lootedItems)
                sum += (long)qty * priceLookup(item);
            TotalLootGp = sum;
            _version++;
        }
    }

    public void SaveToDirectory(string dir)
    {
        Directory.CreateDirectory(dir);
        string safeName = string.Join("_", Name.Split(Path.GetInvalidFileNameChars()));
        string path = Path.Combine(dir, $"{safeName}.json");

        object snapshot;
        lock (_lock)
        {
            var elapsed = GetElapsedUnsafe();
            long supplies = ManualSuppliesGp + AutoSuppliesGp;
            snapshot = new
            {
                Name,
                CreatedAt,
                ElapsedSeconds = (int)elapsed.TotalSeconds,
                TotalExp,
                ExpPerHour = Math.Round(GetExpPerHourUnsafe(elapsed)),
                TotalKills,
                TotalLootGp,
                TotalSuppliesGp = supplies,
                BalanceGp = TotalLootGp - supplies,
                TotalDamageTaken,
                KillsByCreature = new Dictionary<string, int>(_killsByCreature),
                LootedItems = new Dictionary<string, int>(_lootedItems),
                SuppliesUsed = new Dictionary<string, int>(_suppliesUsed)
            };
        }

        File.WriteAllText(path, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
    }

    private TimeSpan GetElapsedUnsafe() =>
        _accumulatedTime + (IsRunning && _segmentStart.HasValue
            ? DateTime.UtcNow - _segmentStart.Value
            : TimeSpan.Zero);

    private double GetExpPerHourUnsafe(TimeSpan elapsed)
    {
        double hours = elapsed.TotalHours;
        return hours >= 1.0 / 3600.0 ? TotalExp / hours : 0;
    }

    private bool TryAutoStartUnsafe(bool forceIfPaused)
    {
        if (_pausedByUser && !forceIfPaused)
            return false;

        if (!IsRunning)
        {
            _pausedByUser = false;
            IsRunning = true;
            _segmentStart = DateTime.UtcNow;
        }
        return true;
    }

    private void AddLogUnsafe(string kind, string text)
    {
        _recentLogs.Add(new HuntLogEntry { Timestamp = DateTime.Now, Kind = kind, Text = text });
        if (_recentLogs.Count > 250)
            _recentLogs.RemoveRange(0, _recentLogs.Count - 250);
    }
}
