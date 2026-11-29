namespace Tibiantislyzer.Models;

public sealed record TimerPreset(
    string Id,
    string Label,
    string Category, // "Luz", "Magia", "Anel"
    int DurationSeconds,
    int WarnBeforeSeconds,
    string? SpellWords = null,
    string? RingItemName = null);

public sealed record ActiveTimerSnapshot(
    string Id,
    string Label,
    string Category,
    TimeSpan Remaining,
    TimeSpan TotalDuration,
    double PercentRemaining,
    bool IsWarning,
    bool IsExpired);

public sealed record TimerAlertEvent(string Id, string Label, bool IsExpired, TimeSpan Remaining);

/// <summary>
/// Thread-safe manager for Tibia 7.4 passive light, spell, and ring countdown timers.
/// Tracks active timers, warning thresholds (e.g. <= 30s left), and brief post-expiry "RENOVAR!" cues.
/// </summary>
public sealed class TimerTracker
{
    public static readonly IReadOnlyList<TimerPreset> Presets =
    [
        // Light
        new("utevo_lux", "Utevo Lux", "Luz", 370, 30, SpellWords: "utevo lux"),
        new("utevo_gran_lux", "Utevo Gran Lux", "Luz", 695, 30, SpellWords: "utevo gran lux"),
        new("utevo_vis_lux", "Utevo Vis Lux", "Luz", 1980, 45, SpellWords: "utevo vis lux"),
        new("torch", "Tocha (Torch)", "Luz", 1200, 45),

        // Spells
        new("utamo_vita", "Utamo Vita (Shield)", "Magia", 200, 20, SpellWords: "utamo vita"),
        new("utana_vid", "Utana Vid (Invis)", "Magia", 200, 20, SpellWords: "utana vid"),
        new("utani_hur", "Utani Hur (Haste)", "Magia", 33, 6, SpellWords: "utani hur"),
        new("utani_gran_hur", "Utani Gran Hur", "Magia", 22, 5, SpellWords: "utani gran hur"),

        // Rings (authentic 7.4 durations)
        new("life_ring", "Life Ring", "Anel", 1200, 45, RingItemName: "life ring"),
        new("ring_of_healing", "Ring of Healing", "Anel", 450, 30, RingItemName: "ring of healing"),
        new("time_ring", "Time Ring", "Anel", 600, 30, RingItemName: "time ring"),
        new("stealth_ring", "Stealth Ring", "Anel", 600, 30, RingItemName: "stealth ring"),
        new("energy_ring", "Energy Ring", "Anel", 600, 30, RingItemName: "energy ring"),
        new("skill_ring", "Skill Ring (30m)", "Anel", 1800, 45, RingItemName: "sword ring"),
    ];

    private sealed class RunningTimer
    {
        public TimerPreset Preset { get; }
        public DateTime ExpiresUtc { get; set; }
        public TimeSpan TotalDuration { get; set; }
        public bool WarningFired { get; set; }
        public bool ExpiredFired { get; set; }

        public RunningTimer(TimerPreset preset, TimeSpan duration)
        {
            Preset = preset;
            TotalDuration = duration;
            ExpiresUtc = DateTime.UtcNow + duration;
        }
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, RunningTimer> _active = new(StringComparer.OrdinalIgnoreCase);

    public static TimerPreset? FindPresetById(string id) =>
        Presets.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static TimerPreset? FindPresetBySpellWords(string spellWords) =>
        Presets.FirstOrDefault(p => p.SpellWords is not null &&
            p.SpellWords.Equals(spellWords.Trim(), StringComparison.OrdinalIgnoreCase));

    public static TimerPreset? FindPresetByRingName(string itemName)
    {
        string clean = itemName.Trim().ToLowerInvariant();
        if (clean is "axe ring" or "sword ring" or "club ring")
            return FindPresetById("skill_ring");
        return Presets.FirstOrDefault(p => p.RingItemName is not null &&
            p.RingItemName.Equals(clean, StringComparison.OrdinalIgnoreCase));
    }

    public void StartOrRestart(string presetId, TimeSpan? customRemaining = null)
    {
        var preset = FindPresetById(presetId);
        if (preset is null) return;

        var total = TimeSpan.FromSeconds(preset.DurationSeconds);
        var rem = customRemaining.HasValue && customRemaining.Value > TimeSpan.Zero
            ? customRemaining.Value
            : total;
        if (rem > total) total = rem;

        lock (_lock)
        {
            // Light spells replace each other (casting utevo gran lux overrides utevo lux)
            if (preset.Category == "Luz" && preset.Id != "torch")
            {
                foreach (var key in _active.Keys.Where(k => k is "utevo_lux" or "utevo_gran_lux" or "utevo_vis_lux").ToList())
                    _active.Remove(key);
            }

            // Haste spells replace each other
            if (preset.Id is "utani_hur" or "utani_gran_hur")
            {
                _active.Remove("utani_hur");
                _active.Remove("utani_gran_hur");
            }

            _active[preset.Id] = new RunningTimer(preset, total)
            {
                ExpiresUtc = DateTime.UtcNow + rem
            };
        }
    }

    public void Stop(string presetId)
    {
        lock (_lock)
        {
            _active.Remove(presetId);
        }
    }

    public void StopAll()
    {
        lock (_lock)
        {
            _active.Clear();
        }
    }

    /// <summary>
    /// Advances timer states, purges timers expired > 15 seconds ago, and returns any newly triggered warnings/expiries.
    /// </summary>
    public List<TimerAlertEvent> TickAndCollectAlerts(int? overrideWarnSeconds = null)
    {
        var alerts = new List<TimerAlertEvent>();
        var now = DateTime.UtcNow;

        lock (_lock)
        {
            var toRemove = new List<string>();
            foreach (var (id, t) in _active)
            {
                var rem = t.ExpiresUtc - now;
                if (rem.TotalSeconds <= -15)
                {
                    toRemove.Add(id);
                    continue;
                }

                if (rem <= TimeSpan.Zero)
                {
                    if (!t.ExpiredFired)
                    {
                        t.ExpiredFired = true;
                        alerts.Add(new TimerAlertEvent(id, t.Preset.Label, IsExpired: true, TimeSpan.Zero));
                    }
                    continue;
                }

                int warnSec = Math.Min(overrideWarnSeconds ?? t.Preset.WarnBeforeSeconds, Math.Max(3, t.Preset.DurationSeconds / 2));
                if (!t.WarningFired && rem.TotalSeconds <= warnSec)
                {
                    t.WarningFired = true;
                    alerts.Add(new TimerAlertEvent(id, t.Preset.Label, IsExpired: false, rem));
                }
            }

            foreach (var k in toRemove)
                _active.Remove(k);
        }

        return alerts;
    }

    public IReadOnlyList<ActiveTimerSnapshot> GetActiveSnapshots(int? overrideWarnSeconds = null)
    {
        var now = DateTime.UtcNow;
        var list = new List<ActiveTimerSnapshot>();

        lock (_lock)
        {
            foreach (var t in _active.Values)
            {
                var rem = t.ExpiresUtc - now;
                if (rem.TotalSeconds <= -15) continue;

                bool expired = rem <= TimeSpan.Zero;
                var clampedRem = expired ? TimeSpan.Zero : rem;
                double pct = t.TotalDuration.TotalSeconds > 0
                    ? Math.Clamp(100.0 * clampedRem.TotalSeconds / t.TotalDuration.TotalSeconds, 0, 100)
                    : 0;
                int warnSec = Math.Min(overrideWarnSeconds ?? t.Preset.WarnBeforeSeconds, Math.Max(3, t.Preset.DurationSeconds / 2));
                bool warning = !expired && clampedRem.TotalSeconds <= warnSec;

                list.Add(new ActiveTimerSnapshot(
                    t.Preset.Id,
                    t.Preset.Label,
                    t.Preset.Category,
                    clampedRem,
                    t.TotalDuration,
                    pct,
                    warning,
                    expired));
            }
        }

        return list.OrderBy(x => x.IsExpired ? -1 : x.Remaining.TotalSeconds).ToList();
    }
}
