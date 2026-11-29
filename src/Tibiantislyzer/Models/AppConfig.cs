namespace Tibiantislyzer.Models;

public sealed class WindowConfig
{
    public string Title { get; set; } = "";
    public string ClassName { get; set; } = "";
    /// <summary>"window" (PrintWindow, works covered) or "screen" (BitBlt fallback).</summary>
    public string CaptureMode { get; set; } = "window";
}

public sealed class BarConfig
{
    public int X0 { get; set; }
    public int X1 { get; set; }
    public int Y { get; set; }
    /// <summary>'r' for HP bar, 'b' for Mana bar, 'g' for Skill bar.</summary>
    public char Channel { get; set; } = 'r';
    public int Threshold { get; set; } = 50;

    public int UsablePixels => Math.Max(1, X1 - X0 - 2);
}

public sealed class RectConfig
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public bool IsValid => Width >= 20 && Height >= 10;
}

public sealed class AppConfig
{
    public WindowConfig? TargetWindow { get; set; }
    public BarConfig? HpBar { get; set; }
    public BarConfig? ManaBar { get; set; }

    /// <summary>Region around the Experience number in the Skills window (pixel-exact bitmap font).</summary>
    public RectConfig? ExpNumberRegion { get; set; }

    /// <summary>Region of Default Chat / Status Bar for You lose / You advanced OCR.</summary>
    public RectConfig? GameMessagesRegion { get; set; }

    /// <summary>Region of the open Gold Backpack container for automatic GP counting.</summary>
    public RectConfig? GoldBackpackRegion { get; set; }

    // Training calibration (Skills panel bars + Battle List target box)
    public string TrainingVocation { get; set; } = "Knight";
    public string PrimarySkillKind { get; set; } = "Melee"; // "Melee" or "Distance"
    public BarConfig? PrimarySkillBar { get; set; }
    public BarConfig? ShieldingSkillBar { get; set; }
    public BarConfig? MagicSkillBar { get; set; }
    public RectConfig? BattleListRegion { get; set; }

    // Alerts & Popups
    public bool SoundEnabled { get; set; } = true;
    public bool LowHpAlertEnabled { get; set; } = true;
    public int LowHpPercent { get; set; } = 45;
    public bool ManaAlertEnabled { get; set; } = false;
    public int ManaAlertPoints { get; set; } = 30;
    public string ManaSpellLabel { get; set; } = "EXURA";
    public bool TargetLostAlertEnabled { get; set; } = true;
    public bool FoodAlertEnabled { get; set; } = true;
    public double FoodAlertMinutes { get; set; } = 2.5;
    public bool IdleAlertEnabled { get; set; } = true;
    public double IdleAlertMinutes { get; set; } = 12.0;

    public bool RareLootPopupEnabled { get; set; } = true;
    public int RareLootMinValueGp { get; set; } = 1000;
    public bool LookPricePopupEnabled { get; set; } = true;
    public bool AutoScanViewportLook { get; set; } = true;
    public bool AddLookedItemToLoot { get; set; } = true;
    public bool LevelUpPopupEnabled { get; set; } = true;

    // Auto-screenshots
    public bool ScreenshotOnLevelUp { get; set; } = true;
    public bool ScreenshotOnRareLoot { get; set; } = true;

    // Passive Light / Spell / Ring Timers
    public bool TimerAlertsEnabled { get; set; } = true;
    public bool TimerPopupEnabled { get; set; } = true;
    public bool AutoDetectSpellsInChat { get; set; } = true;
    public int TimerWarnSeconds { get; set; } = 30;
    /// <summary>Optional passive hotkey bindings: presetId -> key name (e.g. "utevo_gran_lux" -> "F5"). Only listens when Tibiantis is focused.</summary>
    public Dictionary<string, string> TimerHotkeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Overlay HUD
    public bool OverlayEnabled { get; set; } = true;
    /// <summary>When true, overlay automatically hides whenever Tibiantis (or Tibiantislyzer) is not focused.</summary>
    public bool OverlayOnlyWhenGameFocused { get; set; } = true;
    /// <summary>"hunt" or "training".</summary>
    public string OverlayMode { get; set; } = "hunt";
    public bool OverlayCompactMode { get; set; } = false;
    public bool OverlayClickThrough { get; set; } = false;
    public double OverlayOpacity { get; set; } = 0.88;
    public int OverlayX { get; set; } = 40;
    public int OverlayY { get; set; } = 40;

    // Performance
    public int BarPollIntervalMs { get; set; } = 250;
    public int OcrPollIntervalMs { get; set; } = 850;
}
