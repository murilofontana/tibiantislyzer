using Tibiantislyzer.Data;

namespace Tibiantislyzer.Models;

public sealed record SkillProgressSnapshot(
    string Label,
    string SkillKind,
    bool IsCalibrated,
    int? CurrentLevel,
    double? CurrentPercent,
    double SessionGainPercent,
    double? MeasuredPercentPerHour,
    TimeSpan? EstimatedTimeToNext,
    bool EtaIsMeasured);

public sealed record TrainingSnapshot(
    long Version,
    bool IsRunning,
    bool IsPausedByUser,
    TimeSpan Elapsed,
    SkillProgressSnapshot PrimarySkill,
    SkillProgressSnapshot ShieldingSkill,
    SkillProgressSnapshot MagicSkill,
    bool BattleListCalibrated,
    bool HasTarget,
    bool NeedsFood,
    TimeSpan IdleDuration,
    bool IsIdleAlert,
    bool ManaReadyForSpell,
    string ManaSpellText);

/// <summary>
/// Thread-safe training session tracker for Tibiantis:
/// Tracks Melee/Distance, Shielding, and Magic Level bars + exact levels, real %/h pace,
/// authentic 7.4 fallback ETA, Battle List target status, food regeneration, and anti-idle timer.
/// </summary>
public sealed class TrainingSession
{
    private sealed class SkillTracker
    {
        public string Label;
        public string SkillKind; // "Melee", "Distance", "Shielding", "Magic"
        public int? CurrentLevel;
        public double? CurrentPercent;
        public double SessionGainPercent;

        private int? _lastLevel;
        private double? _lastPercent;
        private double? _candidatePct;
        private int _candidateHits;

        public SkillTracker(string label, string skillKind)
        {
            Label = label;
            SkillKind = skillKind;
        }

        public void Reset()
        {
            SessionGainPercent = 0;
            _lastLevel = CurrentLevel;
            _lastPercent = CurrentPercent;
            _candidatePct = null;
            _candidateHits = 0;
        }

        public void ResetBaseline()
        {
            _lastLevel = null;
            _lastPercent = null;
            _candidatePct = null;
            _candidateHits = 0;
        }

        public bool Update(int? level, double? pct, bool accumulateGain)
        {
            bool changed = false;

            if (level.HasValue && CurrentLevel != level)
            {
                CurrentLevel = level;
                changed = true;
            }

            if (!pct.HasValue)
                return changed;

            // Round to 0.5% to filter 1-pixel jitter
            double rounded = Math.Round(Math.Clamp(pct.Value, 0, 100) * 2.0) / 2.0;

            if (_candidatePct != rounded)
            {
                _candidatePct = rounded;
                _candidateHits = 1;
                return changed;
            }
            _candidateHits++;
            if (_candidateHits < 2)
                return changed;

            if (!CurrentPercent.HasValue || Math.Abs(CurrentPercent.Value - rounded) >= 0.4)
            {
                CurrentPercent = rounded;
                changed = true;
            }

            if (!_lastPercent.HasValue)
            {
                _lastPercent = rounded;
                _lastLevel = level ?? CurrentLevel;
                return changed;
            }

            double prevPct = _lastPercent.Value;
            int? prevLvl = _lastLevel;
            int? curLvl = level ?? CurrentLevel;

            double delta = 0;
            if (curLvl.HasValue && prevLvl.HasValue && curLvl.Value == prevLvl.Value + 1)
            {
                // Skill level up!
                delta = (100.0 - prevPct) + rounded;
                _lastLevel = curLvl;
                _lastPercent = rounded;
            }
            else if (rounded > prevPct && (rounded - prevPct) <= 25.0)
            {
                delta = rounded - prevPct;
                _lastPercent = rounded;
            }
            else if (prevPct >= 92.0 && rounded <= 10.0)
            {
                // Bar wrapped 98% -> 1% even if level text wasn't read on the exact tick
                delta = (100.0 - prevPct) + rounded;
                _lastPercent = rounded;
                if (curLvl.HasValue) _lastLevel = curLvl;
            }

            if (accumulateGain && delta > 0)
            {
                SessionGainPercent += delta;
                changed = true;
            }

            return changed;
        }

        public void Simulate(int level, double pct, double gainDelta)
        {
            CurrentLevel = level;
            CurrentPercent = Math.Clamp(pct, 0, 100);
            _lastLevel = level;
            _lastPercent = CurrentPercent;
            SessionGainPercent += gainDelta;
        }

        public SkillProgressSnapshot ToSnapshot(bool calibrated, Tibia74Calculators.Vocation voc, TimeSpan elapsed)
        {
            double? remaining = CurrentPercent.HasValue ? Math.Max(0, 100.0 - CurrentPercent.Value) : null;
            double? measuredPerHour = null;
            TimeSpan? eta = null;
            bool etaMeasured = false;

            // Use real measured %/h once we have >= 1.0% gain and >= 90s elapsed
            if (SessionGainPercent >= 1.0 && elapsed.TotalSeconds >= 90)
            {
                measuredPerHour = SessionGainPercent / elapsed.TotalHours;
                if (remaining.HasValue && measuredPerHour > 0.01)
                {
                    eta = TimeSpan.FromHours(remaining.Value / measuredPerHour.Value);
                    etaMeasured = true;
                }
            }

            // Fallback to authentic Tibia 7.4 formula while warming up
            if (!eta.HasValue && CurrentLevel.HasValue && remaining.HasValue)
            {
                if (SkillKind.Equals("Magic", StringComparison.OrdinalIgnoreCase))
                {
                    long manaNeeded = Tibia74Calculators.ManaNeededForMagicLevel(voc, CurrentLevel.Value, CurrentLevel.Value + 1, remaining.Value);
                    // Classic 7.4 passive regen (~1 mana / 3s promoted mage, 4s pally, 6s knight)
                    double secPerMana = voc switch
                    {
                        Tibia74Calculators.Vocation.Sorcerer or Tibia74Calculators.Vocation.Druid => 2.0,
                        Tibia74Calculators.Vocation.Paladin => 3.0,
                        _ => 6.0
                    };
                    eta = TimeSpan.FromSeconds(manaNeeded * secPerMana);
                }
                else
                {
                    var (_, estTime) = Tibia74Calculators.SkillTrainingEstimate(
                        voc, SkillKind, CurrentLevel.Value, CurrentLevel.Value + 1, remaining.Value);
                    eta = estTime;
                }
            }

            return new SkillProgressSnapshot(
                Label,
                SkillKind,
                calibrated,
                CurrentLevel,
                CurrentPercent,
                SessionGainPercent,
                measuredPerHour,
                eta,
                etaMeasured);
        }
    }

    private readonly object _lock = new();
    private DateTime? _segmentStart;
    private TimeSpan _accumulated = TimeSpan.Zero;
    private bool _pausedByUser;
    private long _version = 1;

    private readonly SkillTracker _primary = new("Ataque (Melee)", "Melee");
    private readonly SkillTracker _shielding = new("Shielding", "Shielding");
    private readonly SkillTracker _magic = new("Magic Level", "Magic");

    private bool _hasTarget;
    private bool _needsFood;
    private DateTime _lastMoveUtc = DateTime.UtcNow;
    private bool _manaReadyForSpell;

    public bool IsRunning { get; private set; }

    public void ConfigureSkillTypes(string primaryKind)
    {
        lock (_lock)
        {
            _primary.SkillKind = primaryKind;
            _primary.Label = primaryKind.Equals("Distance", StringComparison.OrdinalIgnoreCase)
                ? "Distance"
                : "Ataque (Melee)";
            _version++;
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
                _accumulated += DateTime.UtcNow - _segmentStart.Value;
            _segmentStart = null;
            IsRunning = false;
            _version++;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _accumulated = TimeSpan.Zero;
            _segmentStart = null;
            _pausedByUser = false;
            IsRunning = false;
            _primary.Reset();
            _shielding.Reset();
            _magic.Reset();
            _needsFood = false;
            _lastMoveUtc = DateTime.UtcNow;
            _version++;
        }
    }

    public void ResetBaselines()
    {
        lock (_lock)
        {
            _primary.ResetBaseline();
            _shielding.ResetBaseline();
            _magic.ResetBaseline();
        }
    }

    public void RecordMovement()
    {
        lock (_lock)
        {
            _lastMoveUtc = DateTime.UtcNow;
        }
    }

    public void UpdateReadings(
        int? primaryLvl, double? primaryPct,
        int? shieldLvl, double? shieldPct,
        int? magicLvl, double? magicPct,
        bool hasTarget, bool needsFood, bool manaReady)
    {
        lock (_lock)
        {
            bool shouldAccumulate = !_pausedByUser;
            if (shouldAccumulate && !IsRunning && (primaryPct.HasValue || shieldPct.HasValue || magicPct.HasValue))
            {
                IsRunning = true;
                _segmentStart = DateTime.UtcNow;
            }

            bool changed = false;
            changed |= _primary.Update(primaryLvl, primaryPct, shouldAccumulate && IsRunning);
            changed |= _shielding.Update(shieldLvl, shieldPct, shouldAccumulate && IsRunning);
            changed |= _magic.Update(magicLvl, magicPct, shouldAccumulate && IsRunning);

            if (_hasTarget != hasTarget || _needsFood != needsFood || _manaReadyForSpell != manaReady)
            {
                _hasTarget = hasTarget;
                _needsFood = needsFood;
                _manaReadyForSpell = manaReady;
                changed = true;
            }

            if (changed) _version++;
        }
    }

    public void InjectSimulation()
    {
        lock (_lock)
        {
            _pausedByUser = false;
            if (!IsRunning)
            {
                IsRunning = true;
                _segmentStart = DateTime.UtcNow - TimeSpan.FromMinutes(35);
            }
            double nextPrim = ((_primary.CurrentPercent ?? 62.0) + 2.5) % 100.0;
            double nextShld = ((_shielding.CurrentPercent ?? 70.0) + 3.0) % 100.0;
            double nextMl = ((_magic.CurrentPercent ?? 41.0) + 1.5) % 100.0;
            _primary.Simulate(_primary.CurrentLevel ?? 68, nextPrim, 2.5);
            _shielding.Simulate(_shielding.CurrentLevel ?? 67, nextShld, 3.0);
            _magic.Simulate(_magic.CurrentLevel ?? 5, nextMl, 1.5);
            _hasTarget = true;
            _needsFood = false;
            _manaReadyForSpell = true;
            _version++;
        }
    }

    public TrainingSnapshot GetSnapshot(AppConfig cfg)
    {
        lock (_lock)
        {
            var elapsed = _accumulated + (IsRunning && _segmentStart.HasValue
                ? DateTime.UtcNow - _segmentStart.Value
                : TimeSpan.Zero);

            if (!Enum.TryParse<Tibia74Calculators.Vocation>(cfg.TrainingVocation, true, out var voc))
                voc = Tibia74Calculators.Vocation.Knight;

            var idle = DateTime.UtcNow - _lastMoveUtc;
            bool idleAlert = cfg.IdleAlertEnabled && idle.TotalMinutes >= Math.Max(1.0, cfg.IdleAlertMinutes);

            return new TrainingSnapshot(
                _version,
                IsRunning,
                _pausedByUser,
                elapsed,
                _primary.ToSnapshot(cfg.PrimarySkillBar is not null, voc, elapsed),
                _shielding.ToSnapshot(cfg.ShieldingSkillBar is not null, voc, elapsed),
                _magic.ToSnapshot(cfg.MagicSkillBar is not null, voc, elapsed),
                cfg.BattleListRegion is { IsValid: true },
                _hasTarget,
                _needsFood,
                idle,
                idleAlert,
                _manaReadyForSpell,
                string.IsNullOrWhiteSpace(cfg.ManaSpellLabel) ? "EXURA" : cfg.ManaSpellLabel);
        }
    }
}
