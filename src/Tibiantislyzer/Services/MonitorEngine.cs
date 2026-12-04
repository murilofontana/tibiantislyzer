using Tibiantislyzer.Capture;
using Tibiantislyzer.Data;
using Tibiantislyzer.Models;
using Tibiantislyzer.Parsing;

namespace Tibiantislyzer.Services;

public sealed record VitalsSnapshot(
    bool WindowFound,
    bool WindowMinimized,
    bool GameIsFocused,
    double? HpPercent,
    int? HpNumber,
    double? ManaPercent,
    int? ManaNumber,
    long? CurrentExp);

public sealed record RareLootNotification(string Creature, string ItemName, int Quantity, int TotalValueGp);
public sealed record LookPriceNotification(string ItemName, int Quantity, int UnitPriceGp, string NpcBuyer, double WeightOz, bool AddedToLoot);

/// <summary>
/// Background passive monitor for Tibiantis (Tibia 7.72 client):
/// - Reads HP/Mana bars & numbers + Skills Experience + Training skill bars via pixel-exact bitmap templates (~4 Hz)
/// - Monitors focus state (for overlay auto-hide), Battle List target, food regen, and anti-idle timer
/// - Scans open Gold Backpack for automatic GP counting (~2 Hz)
/// - Auto-scans center-screen Look green text ("You see...") + optional Default Chat via Windows OCR
/// Zero memory access, zero input injection.
/// </summary>
public sealed class MonitorEngine : IDisposable
{
    // Arrow keys, Home/End/PgUp/PgDn, Numpad 1-9 (except 5) — exact same idle-reset keys as vigia_tibia.py
    private static readonly int[] MoveKeys =
    [
        0x25, 0x26, 0x27, 0x28, 0x21, 0x22, 0x23, 0x24,
        0x61, 0x62, 0x63, 0x64, 0x66, 0x67, 0x68, 0x69
    ];

    private static readonly Dictionary<string, int> HotkeyVirtualKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["F1"] = 0x70, ["F2"] = 0x71, ["F3"] = 0x72, ["F4"] = 0x73,
        ["F5"] = 0x74, ["F6"] = 0x75, ["F7"] = 0x76, ["F8"] = 0x77,
        ["F9"] = 0x78, ["F10"] = 0x79, ["F11"] = 0x7A, ["F12"] = 0x7B,
    };

    private readonly object _windowSync = new();
    private readonly object _expSync = new();
    private readonly object _goldSync = new();
    private readonly object _hotkeySync = new();
    private readonly ConfigService _configService;
    private readonly Tibia74Database _db;
    private readonly ServerLogParser _parser;
    private readonly ServerLogOcr _ocr;
    private readonly string _screenshotsDir;

    private TibiaWindow? _window;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private int _disposed;

    private long? _lastExpReading;
    private long? _candidateExp;
    private int _candidateExpHits;

    private int? _lastGoldTotal;
    private int? _lastPlatCount;
    private int? _candidateGold;
    private int _candidateGoldHits;

    public int? CurrentBackpackGoldGp => Volatile.Read(ref _lastObservedGoldGpBoxed)?.Value;
    private sealed record IntBox(int Value);
    private IntBox? _lastObservedGoldGpBoxed;

    // Training safety trackers
    private DateTime _lastRegenUtc = DateTime.UtcNow;
    private int? _prevHpForRegen;
    private int? _prevManaForRegen;
    private double? _prevHpPctForRegen;
    private double? _prevManaPctForRegen;
    private DateTime? _targetMissingSinceUtc;
    private bool _hadTargetRecently;

    private DateTime _lastLowHpBeep = DateTime.MinValue;
    private DateTime _lastManaBeep = DateTime.MinValue;
    private DateTime _lastTargetBeep = DateTime.MinValue;
    private DateTime _lastFoodBeep = DateTime.MinValue;
    private DateTime _lastIdleBeep = DateTime.MinValue;

    public HuntSession Session { get; } = new();
    public TrainingSession Training { get; } = new();
    public TimerTracker Timers { get; } = new();
    public bool OcrAvailable => _ocr.IsAvailable;

    public IntPtr AttachedWindowHandle
    {
        get
        {
            lock (_windowSync)
                return _window is { Exists: true } ? _window.Handle : IntPtr.Zero;
        }
    }

    public bool IsForegroundWindowGame(IntPtr fgHwnd)
    {
        if (fgHwnd == IntPtr.Zero)
            return false;

        TibiaWindow? win;
        lock (_windowSync)
            win = _window;

        if (win is { Exists: true } && win.IsForegroundOrSameProcess(fgHwnd))
            return true;

        var (title, cls) = TibiaWindow.GetWindowInfo(fgHwnd);
        return TibiaWindow.LooksLikeTibiantisWindow(title, cls);
    }

    public event Action<VitalsSnapshot>? VitalsUpdated;
    public event Action? SessionUpdated;
    public event Action<RareLootNotification>? RareLootDetected;
    public event Action<LookPriceNotification>? ItemLookedUp;
    public event Action<AdvancementEvent>? AdvancementDetected;
    public event Action<TimerAlertEvent>? TimerAlertTriggered;
    public event Action<string>? StatusMessage;

    public MonitorEngine(ConfigService configService, Tibia74Database db, string baseDir)
    {
        _configService = configService;
        _db = db;
        _parser = new ServerLogParser(db);
        _ocr = new ServerLogOcr();
        _screenshotsDir = Path.Combine(baseDir, "screenshots");
        Training.ConfigureSkillTypes(configService.Config.PrimarySkillKind);
    }

    public void AttachWindow(IntPtr hwnd, string title, string className, string captureMode = "window")
    {
        lock (_windowSync)
        {
            _window = new TibiaWindow(hwnd, captureMode);
            ResetExpBaseline();
            ResetGoldBaseline();
            Training.ResetBaselines();
        }
        _configService.Config.TargetWindow = new WindowConfig
        {
            Title = title,
            ClassName = className,
            CaptureMode = captureMode
        };
        _configService.Save();
        _ocr.ResetHistory();
        StatusMessage?.Invoke($"Janela conectada: {title}");
    }

    public void ResetExpBaseline()
    {
        lock (_expSync)
        {
            _candidateExpHits = 0;
            _candidateExp = null;
            _lastExpReading = null;
        }
    }

    public void ResetGoldBaseline()
    {
        lock (_goldSync)
        {
            _candidateGoldHits = 0;
            _candidateGold = null;
            _lastGoldTotal = null;
            _lastPlatCount = null;
            Volatile.Write(ref _lastObservedGoldGpBoxed, null);
        }
    }

    private long? GetLastExpSnapshot()
    {
        lock (_expSync)
            return _lastExpReading;
    }

    public CapturedFrame? CaptureCurrentFrame()
    {
        var win = EnsureWindowAttached();
        return win?.Capture(reuseBuffer: false);
    }

    public Point? ScreenToClient(Point screenPt)
    {
        var win = EnsureWindowAttached();
        return win is { Exists: true } ? win.ScreenToClient(screenPt) : null;
    }

    public void Start()
    {
        if (_cts is not null) return;
        var cts = new CancellationTokenSource();
        _cts = cts;
        _loopTask = Task.Run(() => RunLoopAsync(cts));
    }

    public void Stop()
    {
        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
    }

    public void InjectSimulatedExpDelta(int expDelta)
    {
        string? creature = _db.DescribeCreaturesByExp(expDelta);
        Session.RecordExp(expDelta, creature, isManualOrSim: true);
        SessionUpdated?.Invoke();
    }

    public void InjectSimulatedLogLine(string line)
    {
        ProcessLogLine(line, frameForScreenshot: null, isManualOrSim: true);
    }

    private async Task RunLoopAsync(CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var lastChatOcr = DateTime.MinValue;
        var lastLookScan = DateTime.MinValue;
        var lastGoldScan = DateTime.MinValue;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var cfg = _configService.Config;
                try
                {
                    var win = EnsureWindowAttached();
                    IntPtr fg = NativeWin32.GetForegroundWindow();
                    bool gameFocused = IsForegroundWindowGame(fg);

                    // Drain move key state; reset anti-idle timer only if Tibiantis is focused
                    if (PollMovementKeyPressed() && gameFocused)
                        Training.RecordMovement();

                    // Passive hotkey listener: detect user pressing their own F1-F12 spell hotkey while Tibiantis is focused
                    PollPassiveTimerHotkeys(cfg, gameFocused);

                    // Tick active light/spell/ring countdown timers and trigger warning/expiry alerts
                    TickTimersAndNotify(cfg);

                    if (win is null || !win.Exists)
                    {
                        VitalsUpdated?.Invoke(new VitalsSnapshot(false, false, false, null, null, null, null, GetLastExpSnapshot()));
                    }
                    else if (win.IsMinimized)
                    {
                        VitalsUpdated?.Invoke(new VitalsSnapshot(true, true, false, null, null, null, null, GetLastExpSnapshot()));
                    }
                    else
                    {
                        var frame = win.Capture(reuseBuffer: true);
                        if (frame is not null)
                        {
                            var now = DateTime.UtcNow;

                            double? hpPct = BarReader.MeasurePercent(frame, cfg.HpBar);
                            int? hpNum = BarReader.ReadBarNumber(frame, cfg.HpBar);
                            double? manaPct = BarReader.MeasurePercent(frame, cfg.ManaBar);
                            int? manaNum = BarReader.ReadBarNumber(frame, cfg.ManaBar);
                            long? expNum = BarReader.ReadNumberInRegion(frame, cfg.ExpNumberRegion);

                            if (expNum.HasValue)
                                HandleExpReading(expNum.Value, cfg, frame);

                            VitalsUpdated?.Invoke(new VitalsSnapshot(true, false, gameFocused, hpPct, hpNum, manaPct, manaNum, GetLastExpSnapshot() ?? expNum));

                            // Training monitors: skill bars, Battle List target, food regen, idle
                            UpdateTrainingMonitors(frame, cfg, now, hpPct, hpNum, manaPct, manaNum);
                            CheckVitalAlerts(cfg, hpPct, manaNum);

                            // 1) Automatic Gold / Platinum Backpack scanner (~2 Hz)
                            if (cfg.GoldBackpackRegion is { IsValid: true } goldRegion &&
                                (now - lastGoldScan).TotalMilliseconds >= 500)
                            {
                                lastGoldScan = now;
                                var goldRes = BackpackGoldReader.ScanGold(frame, goldRegion);
                                if (goldRes is not null)
                                    HandleGoldReading(goldRes);
                            }

                            // 2) Automatic Center-Screen Viewport Look scanner ("You see..." in bright green #00F000)
                            if (cfg.AutoScanViewportLook &&
                                (now - lastLookScan).TotalMilliseconds >= 600)
                            {
                                lastLookScan = now;
                                var lookLines = await _ocr.ReadViewportLookMessagesAsync(frame, cfg.HpBar, cfg.GameMessagesRegion, ct);
                                foreach (var line in lookLines)
                                    ProcessLogLine(line, frame, isManualOrSim: false);
                            }

                            // 3) Calibrated Default Chat / Status Bar OCR
                            if (cfg.GameMessagesRegion is { IsValid: true } region &&
                                (now - lastChatOcr).TotalMilliseconds >= Math.Max(400, cfg.OcrPollIntervalMs))
                            {
                                lastChatOcr = now;
                                var newLines = await _ocr.ReadNewLinesAsync(frame, region, ct);
                                foreach (var line in newLines)
                                    ProcessLogLine(line, frame, isManualOrSim: false);
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    StatusMessage?.Invoke($"Monitor aviso: {ex.Message}");
                }

                await Task.Delay(Math.Clamp(cfg.BarPollIntervalMs, 100, 2000), ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            cts.Dispose();
        }
    }

    private static bool PollMovementKeyPressed()
    {
        bool pressed = false;
        foreach (int vk in MoveKeys)
        {
            if ((NativeWin32.GetAsyncKeyState(vk) & 0x8001) != 0)
                pressed = true;
        }
        return pressed;
    }

    public void SetTimerHotkey(string presetId, string? keyName)
    {
        lock (_hotkeySync)
        {
            if (string.IsNullOrWhiteSpace(keyName) || keyName.Equals("Nenhum", StringComparison.OrdinalIgnoreCase))
                _configService.Config.TimerHotkeys.Remove(presetId);
            else
                _configService.Config.TimerHotkeys[presetId] = keyName.Trim();
            _configService.Save();
        }
    }

    private void PollPassiveTimerHotkeys(AppConfig cfg, bool gameFocused)
    {
        KeyValuePair<string, string>[] snapshot;
        lock (_hotkeySync)
        {
            if (cfg.TimerHotkeys is null || cfg.TimerHotkeys.Count == 0)
                return;
            snapshot = cfg.TimerHotkeys.ToArray();
        }

        // Always drain GetAsyncKeyState bit for bound F-keys so presses outside Tibiantis don't queue up
        foreach (var (presetId, keyName) in snapshot)
        {
            if (string.IsNullOrWhiteSpace(keyName) || !HotkeyVirtualKeys.TryGetValue(keyName.Trim(), out int vk))
                continue;

            bool newlyPressed = (NativeWin32.GetAsyncKeyState(vk) & 0x0001) != 0;
            if (newlyPressed && gameFocused)
            {
                Timers.StartOrRestart(presetId);
            }
        }
    }

    private void TickTimersAndNotify(AppConfig cfg)
    {
        var alerts = Timers.TickAndCollectAlerts(cfg.TimerWarnSeconds);
        if (alerts.Count == 0 || !cfg.TimerAlertsEnabled)
            return;

        foreach (var alert in alerts)
        {
            if (cfg.TimerPopupEnabled)
                TimerAlertTriggered?.Invoke(alert);

            if (cfg.SoundEnabled)
            {
                bool expired = alert.IsExpired;
                _ = Task.Run(() =>
                {
                    if (expired)
                    {
                        NativeWin32.Beep(980, 110);
                        NativeWin32.Beep(740, 140);
                    }
                    else
                    {
                        NativeWin32.Beep(780, 100);
                    }
                });
            }
        }
    }

    private void UpdateTrainingMonitors(
        CapturedFrame frame, AppConfig cfg, DateTime now,
        double? hpPct, int? hpNum, double? manaPct, int? manaNum)
    {
        double? primPct = BarReader.MeasurePercent(frame, cfg.PrimarySkillBar);
        int? primLvl = BarReader.ReadSkillLevelAboveBar(frame, cfg.PrimarySkillBar);

        double? shldPct = BarReader.MeasurePercent(frame, cfg.ShieldingSkillBar);
        int? shldLvl = BarReader.ReadSkillLevelAboveBar(frame, cfg.ShieldingSkillBar);

        double? magicPct = BarReader.MeasurePercent(frame, cfg.MagicSkillBar);
        int? magicLvl = BarReader.ReadSkillLevelAboveBar(frame, cfg.MagicSkillBar);

        // Battle List target monitor (2s confirmation debounce)
        bool hasTarget = false;
        bool targetLostConfirmed = false;
        if (cfg.BattleListRegion is { IsValid: true })
        {
            bool visibleNow = BarReader.HasBattleTarget(frame, cfg.BattleListRegion);
            if (visibleNow)
            {
                hasTarget = true;
                _hadTargetRecently = true;
                _targetMissingSinceUtc = null;
            }
            else
            {
                _targetMissingSinceUtc ??= now;
                if ((now - _targetMissingSinceUtc.Value).TotalSeconds >= 2.0)
                    targetLostConfirmed = _hadTargetRecently;
                else
                    hasTarget = _hadTargetRecently;
            }
        }

        // Food / Regeneration monitor (HP or Mana rising below 99% resets timer)
        bool hpNotFull = hpPct.HasValue && hpPct.Value < 98.0;
        bool mpNotFull = manaPct.HasValue && manaPct.Value < 98.0;
        bool rose =
            (hpNum.HasValue && _prevHpForRegen.HasValue && hpNum.Value > _prevHpForRegen.Value) ||
            (manaNum.HasValue && _prevManaForRegen.HasValue && manaNum.Value > _prevManaForRegen.Value) ||
            (hpPct.HasValue && _prevHpPctForRegen.HasValue && hpPct.Value > _prevHpPctForRegen.Value + 0.8) ||
            (manaPct.HasValue && _prevManaPctForRegen.HasValue && manaPct.Value > _prevManaPctForRegen.Value + 0.8);

        if (rose || (!hpNotFull && !mpNotFull))
            _lastRegenUtc = now;

        _prevHpForRegen = hpNum;
        _prevManaForRegen = manaNum;
        _prevHpPctForRegen = hpPct;
        _prevManaPctForRegen = manaPct;

        bool needsFood = cfg.FoodAlertEnabled && (hpNotFull || mpNotFull) &&
                         (now - _lastRegenUtc).TotalMinutes >= Math.Max(0.5, cfg.FoodAlertMinutes);

        bool manaReady = cfg.ManaAlertEnabled && manaNum.HasValue && manaNum.Value >= cfg.ManaAlertPoints;

        Training.UpdateReadings(primLvl, primPct, shldLvl, shldPct, magicLvl, magicPct, hasTarget, needsFood, manaReady);

        // Audio alerts
        if (!cfg.SoundEnabled)
            return;

        if (needsFood && (now - _lastFoodBeep).TotalSeconds >= 30)
        {
            _lastFoodBeep = now;
            _ = Task.Run(() => NativeWin32.Beep(540, 160));
        }

        if (!cfg.OverlayMode.Equals("training", StringComparison.OrdinalIgnoreCase))
            return;

        if (cfg.TargetLostAlertEnabled && targetLostConfirmed && (now - _lastTargetBeep).TotalSeconds >= 15)
        {
            _lastTargetBeep = now;
            _ = Task.Run(() =>
            {
                NativeWin32.Beep(920, 120);
                NativeWin32.Beep(620, 160);
            });
        }

        var trainSnap = Training.GetSnapshot(cfg);
        if (trainSnap.IsIdleAlert && (now - _lastIdleBeep).TotalSeconds >= 25)
        {
            _lastIdleBeep = now;
            _ = Task.Run(() =>
            {
                NativeWin32.Beep(1000, 100);
                NativeWin32.Beep(1000, 100);
            });
        }
    }

    private void HandleGoldReading(GoldScanResult reading)
    {
        int currentTotalGp = reading.TotalGp;
        int currentPlat = reading.PlatinumCoins;
        int deltaGp = 0;
        int deltaPlat = 0;

        lock (_goldSync)
        {
            Volatile.Write(ref _lastObservedGoldGpBoxed, new IntBox(currentTotalGp));
            if (_candidateGold != currentTotalGp)
            {
                _candidateGold = currentTotalGp;
                _candidateGoldHits = 1;
                return;
            }
            _candidateGoldHits++;
            if (_candidateGoldHits < 2)
                return;

            if (!_lastGoldTotal.HasValue)
            {
                _lastGoldTotal = currentTotalGp;
                _lastPlatCount = currentPlat;
                return;
            }

            int prev = _lastGoldTotal.Value;
            if (currentTotalGp == prev)
            {
                _lastPlatCount = currentPlat;
                return;
            }

            int diff = currentTotalGp - prev;
            if (diff is > 0 and <= 2500)
            {
                deltaGp = diff;
                if (_lastPlatCount.HasValue && currentPlat > _lastPlatCount.Value)
                    deltaPlat = currentPlat - _lastPlatCount.Value;
                _lastGoldTotal = currentTotalGp;
                _lastPlatCount = currentPlat;
            }
            else if (diff < 0 && _candidateGoldHits >= 4)
            {
                _lastGoldTotal = currentTotalGp;
                _lastPlatCount = currentPlat;
            }
        }

        if (deltaGp > 0)
        {
            if (deltaPlat > 0 && deltaGp == deltaPlat * 100)
                Session.RecordLootItem("platinum coin", deltaPlat, 100, "Backpack");
            else
                Session.RecordLootItem("gold coin", deltaGp, 1, "Backpack");
            SessionUpdated?.Invoke();
        }
    }

    private void HandleExpReading(long currentExp, AppConfig cfg, CapturedFrame frame)
    {
        long delta = 0;
        long prev = 0;
        bool recordGain = false;

        lock (_expSync)
        {
            if (_candidateExp != currentExp)
            {
                _candidateExp = currentExp;
                _candidateExpHits = 1;
                return;
            }
            _candidateExpHits++;
            if (_candidateExpHits < 2)
                return;

            if (!_lastExpReading.HasValue)
            {
                _lastExpReading = currentExp;
                return;
            }

            prev = _lastExpReading.Value;
            if (currentExp == prev)
                return;

            delta = currentExp - prev;
            if (delta is > 0 and <= 100_000)
            {
                _lastExpReading = currentExp;
                recordGain = true;
            }
            else if (delta < 0 && currentExp >= (long)(prev * 0.82) && _candidateExpHits >= 12)
            {
                _lastExpReading = currentExp;
            }
        }

        if (!recordGain)
            return;

        string? creature = _db.DescribeCreaturesByExp(delta);
        Session.RecordExp((int)delta, creature);
        SessionUpdated?.Invoke();

        int oldLvl = Tibia74Calculators.LevelForExp(prev);
        int newLvl = Tibia74Calculators.LevelForExp(currentExp);
        if (newLvl > oldLvl)
        {
            var adv = new AdvancementEvent($"Level {newLvl}", "Level", newLvl, $"Level Up! Você alcançou o Level {newLvl}!");
            Session.RecordAdvancement(adv.Summary);
            SessionUpdated?.Invoke();

            if (cfg.LevelUpPopupEnabled)
                AdvancementDetected?.Invoke(adv);
            if (cfg.SoundEnabled)
                PlayFanfare();
            if (cfg.ScreenshotOnLevelUp)
                SaveScreenshot(frame, $"level_{newLvl}");
        }
    }

    private TibiaWindow? EnsureWindowAttached()
    {
        lock (_windowSync)
        {
            if (_window is { Exists: true })
                return _window;

            var winCfg = _configService.Config.TargetWindow;
            if (winCfg is null || string.IsNullOrWhiteSpace(winCfg.ClassName))
                return null;

            var hwnd = TibiaWindow.FindWindow(winCfg.ClassName, winCfg.Title);
            if (hwnd == IntPtr.Zero)
                return null;

            _window = new TibiaWindow(hwnd, winCfg.CaptureMode);
            ResetExpBaseline();
            ResetGoldBaseline();
            Training.ResetBaselines();
        }
        _ocr.ResetHistory();
        return _window;
    }

    private void CheckVitalAlerts(AppConfig cfg, double? hpPct, int? manaNum)
    {
        if (!cfg.SoundEnabled) return;

        if (cfg.LowHpAlertEnabled && hpPct.HasValue && hpPct.Value > 0 && hpPct.Value <= cfg.LowHpPercent)
        {
            if ((DateTime.UtcNow - _lastLowHpBeep).TotalSeconds >= 4)
            {
                _lastLowHpBeep = DateTime.UtcNow;
                _ = Task.Run(() =>
                {
                    NativeWin32.Beep(1100, 120);
                    NativeWin32.Beep(880, 150);
                });
            }
        }

        if (cfg.ManaAlertEnabled && manaNum.HasValue && manaNum.Value >= cfg.ManaAlertPoints)
        {
            if ((DateTime.UtcNow - _lastManaBeep).TotalSeconds >= 12)
            {
                _lastManaBeep = DateTime.UtcNow;
                _ = Task.Run(() => NativeWin32.Beep(660, 140));
            }
        }
    }

    private void ProcessLogLine(string line, CapturedFrame? frameForScreenshot, bool isManualOrSim)
    {
        var ev = _parser.Parse(line);
        if (ev is null) return;

        var cfg = _configService.Config;

        switch (ev)
        {
            case ExpEvent e:
                Session.RecordExp(e.Exp, _db.DescribeCreaturesByExp(e.Exp), isManualOrSim);
                SessionUpdated?.Invoke();
                break;

            case LookItemEvent look:
                bool added = false;
                if (cfg.AddLookedItemToLoot)
                {
                    Session.RecordLootItem(look.ItemName, look.Quantity, look.UnitPriceGp, "Look", isManualOrSim);
                    SessionUpdated?.Invoke();
                    added = true;
                }

                if (cfg.LookPricePopupEnabled)
                {
                    ItemLookedUp?.Invoke(new LookPriceNotification(
                        look.ItemName, look.Quantity, look.UnitPriceGp, look.NpcBuyer, look.WeightOz, added));
                }

                int totalLookGp = look.Quantity * look.UnitPriceGp;
                if (_db.IsRareItem(look.ItemName, cfg.RareLootMinValueGp) || totalLookGp >= cfg.RareLootMinValueGp)
                {
                    if (cfg.SoundEnabled)
                        _ = Task.Run(() =>
                        {
                            NativeWin32.Beep(880, 90);
                            NativeWin32.Beep(1174, 140);
                        });
                    if (cfg.ScreenshotOnRareLoot && frameForScreenshot is not null)
                        SaveScreenshot(frameForScreenshot, $"loot_{look.ItemName}");
                }
                break;

            case LootEvent l:
                Session.RecordKillAndLoot(l.Creature, l.Items, isManualOrSim);
                SessionUpdated?.Invoke();

                foreach (var (itemName, qty, unitGp) in l.Items)
                {
                    int totalGp = qty * unitGp;
                    if (_db.IsRareItem(itemName, cfg.RareLootMinValueGp) || totalGp >= cfg.RareLootMinValueGp)
                    {
                        if (cfg.RareLootPopupEnabled)
                            RareLootDetected?.Invoke(new RareLootNotification(l.Creature, itemName, qty, totalGp));

                        if (cfg.SoundEnabled)
                            _ = Task.Run(() =>
                            {
                                NativeWin32.Beep(880, 90);
                                NativeWin32.Beep(1174, 140);
                            });

                        if (cfg.ScreenshotOnRareLoot && frameForScreenshot is not null)
                            SaveScreenshot(frameForScreenshot, $"loot_{itemName}");
                    }
                }
                break;

            case AdvancementEvent a:
                Session.RecordAdvancement(a.Summary);
                SessionUpdated?.Invoke();

                if (cfg.LevelUpPopupEnabled)
                    AdvancementDetected?.Invoke(a);

                if (cfg.SoundEnabled)
                    PlayFanfare();

                if (cfg.ScreenshotOnLevelUp && frameForScreenshot is not null)
                    SaveScreenshot(frameForScreenshot, $"advance_{a.Kind}_{a.NewValue}");
                break;

            case DamageTakenEvent d:
                Session.RecordDamageTaken(d.Damage, d.Source, isManualOrSim);
                SessionUpdated?.Invoke();
                break;

            case SupplyUsedEvent s:
                Session.RecordSupplyUse(s.SupplyName, s.CostGp, isManualOrSim: isManualOrSim);
                SessionUpdated?.Invoke();
                break;

            case SpellCastEvent spell:
                if (cfg.AutoDetectSpellsInChat)
                {
                    var preset = TimerTracker.FindPresetBySpellWords(spell.SpellWords);
                    if (preset is not null)
                        Timers.StartOrRestart(preset.Id);
                }
                break;

            case RingLookDurationEvent ring:
                var ringPreset = TimerTracker.FindPresetByRingName(ring.RingName);
                if (ringPreset is not null)
                    Timers.StartOrRestart(ringPreset.Id, ring.Remaining);
                if (cfg.LookPricePopupEnabled)
                {
                    var itemInfo = _db.FindItem(ring.RingName);
                    if (itemInfo is not null)
                    {
                        ItemLookedUp?.Invoke(new LookPriceNotification(
                            itemInfo.Name, 1, _db.GetItemPrice(itemInfo.Name),
                            $"{itemInfo.NpcBuyer} • Timer {(int)ring.Remaining.TotalMinutes}m", itemInfo.WeightOz, false));
                    }
                }
                break;
        }
    }

    private static void PlayFanfare() =>
        _ = Task.Run(() =>
        {
            NativeWin32.Beep(523, 90);
            NativeWin32.Beep(659, 90);
            NativeWin32.Beep(784, 180);
        });

    private void SaveScreenshot(CapturedFrame frame, string tag)
    {
        try
        {
            string safeTag = string.Join("_", tag.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
            string fileName = $"{DateTime.Now:yyyyMMdd_HHmmss}_{safeTag}.png";
            frame.SavePng(Path.Combine(_screenshotsDir, fileName));
        }
        catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Stop();
        bool exitedCleanly = true;
        try
        {
            if (_loopTask is not null)
                exitedCleanly = _loopTask.Wait(1500);
        }
        catch { }

        if (exitedCleanly)
            _ocr.Dispose();
    }
}
