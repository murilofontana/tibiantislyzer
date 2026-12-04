using System.Drawing;
using System.Drawing.Drawing2D;
using Tibiantislyzer.Capture;
using Tibiantislyzer.Data;
using Tibiantislyzer.Models;
using Tibiantislyzer.Services;

namespace Tibiantislyzer.UI;

/// <summary>
/// Full Tibialyzer-style always-on-top floating HUD overlay with two modes:
/// 1) Hunt Mode: HP/MP (+ spell ready + food cue), Level XP bar + ETA, XP/h, Loot/Supplies/Balance + gp/h, Monsters Killed, Top Loots
/// 2) Training Mode: HP/MP (+ spell ready), Skill progress bars (Attack / Shielding / ML) with % remaining, real %/h, ETA,
///    plus Battle List Target, Food Regen, and Anti-Idle badges.
/// Both modes also render active passive Light / Spell / Ring countdown timers with warning & expiry cues.
/// </summary>
public sealed class HudOverlayForm : Form
{
    private readonly ConfigService _configService;
    private readonly Tibia74Database _db;

    private VitalsSnapshot _vitals = new(false, false, false, null, null, null, null, null);
    private HuntSnapshot? _huntSnap;
    private TrainingSnapshot? _trainSnap;
    private IReadOnlyList<ActiveTimerSnapshot> _timers = Array.Empty<ActiveTimerSnapshot>();

    private bool _dragging;
    private Point _dragStart;
    private bool _clickThrough;
    private bool _allowClose;

    public event Action? ModeToggleRequested;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeWin32.WS_EX_TOPMOST
                        | NativeWin32.WS_EX_NOACTIVATE
                        | NativeWin32.WS_EX_TOOLWINDOW
                        | NativeWin32.WS_EX_LAYERED;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeWin32.WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)NativeWin32.MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
    }

    public HudOverlayForm(ConfigService configService, Tibia74Database db)
    {
        _configService = configService;
        _db = db;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(configService.Config.OverlayX, configService.Config.OverlayY);
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        BackColor = Theme.BgDark;
        Opacity = Math.Clamp(configService.Config.OverlayOpacity, 0.35, 1.0);

        UpdateOverlaySize();

        MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && !_clickThrough)
            {
                _dragging = true;
                _dragStart = e.Location;
            }
        };
        MouseMove += (_, e) =>
        {
            if (_dragging)
                Location = new Point(Left + e.X - _dragStart.X, Top + e.Y - _dragStart.Y);
        };
        MouseUp += (_, _) =>
        {
            if (_dragging)
            {
                _dragging = false;
                _configService.Config.OverlayX = Left;
                _configService.Config.OverlayY = Top;
                _configService.Save();
                EnsureTopMost();
            }
        };
        MouseDoubleClick += (_, e) =>
        {
            if (!_clickThrough && e.Button == MouseButtons.Left && e.Y <= 26)
                ModeToggleRequested?.Invoke();
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetClickThrough(_configService.Config.OverlayClickThrough);
        EnsureTopMost();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible)
            EnsureTopMost();
    }

    /// <summary>
    /// Shows the HUD without stealing focus and forces HWND_TOPMOST Z-order above DX9/OpenGL game windows.
    /// </summary>
    public void ShowTopMostNoActivate()
    {
        if (IsDisposed) return;
        if (!Visible)
            Show();
        EnsureTopMost();
    }

    /// <summary>
    /// Re-asserts HWND_TOPMOST without activating or flickering the overlay.
    /// Needed because WinForms Show() with ShowWithoutActivation=true skips SetWindowPos(HWND_TOPMOST).
    /// </summary>
    public void EnsureTopMost()
    {
        if (IsDisposed || !IsHandleCreated || !Visible)
            return;

        NativeWin32.SetWindowPos(
            Handle,
            NativeWin32.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeWin32.SWP_NOMOVE | NativeWin32.SWP_NOSIZE | NativeWin32.SWP_NOACTIVATE | NativeWin32.SWP_SHOWWINDOW);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _configService.Config.OverlayEnabled = false;
            _configService.Save();
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        if (!IsDisposed)
            Close();
    }

    public void SetClickThrough(bool enabled)
    {
        _clickThrough = enabled;
        if (!IsHandleCreated || IsDisposed) return;
        nint exStyle = NativeWin32.GetWindowLongPtr(Handle, NativeWin32.GWL_EXSTYLE);
        exStyle |= NativeWin32.WS_EX_TOPMOST | NativeWin32.WS_EX_NOACTIVATE | NativeWin32.WS_EX_TOOLWINDOW | NativeWin32.WS_EX_LAYERED;
        if (enabled)
            exStyle |= NativeWin32.WS_EX_TRANSPARENT;
        else
            exStyle &= ~NativeWin32.WS_EX_TRANSPARENT;
        NativeWin32.SetWindowLongPtr(Handle, NativeWin32.GWL_EXSTYLE, exStyle);
        NativeWin32.SetWindowPos(
            Handle,
            NativeWin32.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeWin32.SWP_NOMOVE | NativeWin32.SWP_NOSIZE | NativeWin32.SWP_NOACTIVATE | NativeWin32.SWP_FRAMECHANGED);
        Invalidate();
    }

    public void RefreshMode()
    {
        if (IsDisposed) return;
        UpdateOverlaySize();
        Invalidate();
    }

    public void UpdateVitals(VitalsSnapshot vitals)
    {
        if (IsDisposed) return;
        _vitals = vitals;
        Invalidate();
    }

    public void UpdateSession(HuntSnapshot huntSnap, TrainingSnapshot trainSnap, IReadOnlyList<ActiveTimerSnapshot> activeTimers)
    {
        if (IsDisposed) return;
        _huntSnap = huntSnap;
        _trainSnap = trainSnap;
        _timers = activeTimers;
        UpdateOverlaySize();
        Invalidate();
    }

    private bool IsTrainingMode =>
        _configService.Config.OverlayMode.Equals("training", StringComparison.OrdinalIgnoreCase);

    private void UpdateOverlaySize()
    {
        bool compact = _configService.Config.OverlayCompactMode;
        int w = compact ? 276 : 316;
        int h;

        if (IsTrainingMode)
        {
            int visibleSkills = CountVisibleTrainingSkills();
            int skillBlockH = compact ? 38 : 54;
            h = 80 + Math.Max(1, visibleSkills) * skillBlockH + (compact ? 26 : 34);
        }
        else if (compact)
        {
            h = 158;
        }
        else
        {
            int killRows = Math.Clamp(_huntSnap?.KillsByCreature.Count ?? 0, 1, 4);
            int lootRows = Math.Clamp(_huntSnap?.LootedItems.Count ?? 0, 1, 4);
            h = 204 + 20 + killRows * 16 + 10 + 20 + lootRows * 16 + 10;
        }

        int timerCount = Math.Min(4, _timers.Count);
        if (timerCount > 0)
            h += 24 + timerCount * 19;

        if (Width != w || Height != h)
            Size = new Size(w, h);
    }

    private int CountVisibleTrainingSkills()
    {
        if (_trainSnap is null) return 2;
        int count = 0;
        if (_trainSnap.PrimarySkill.IsCalibrated || _trainSnap.PrimarySkill.CurrentPercent.HasValue) count++;
        if (_trainSnap.ShieldingSkill.IsCalibrated || _trainSnap.ShieldingSkill.CurrentPercent.HasValue) count++;
        if (_trainSnap.MagicSkill.IsCalibrated || _trainSnap.MagicSkill.CurrentPercent.HasValue) count++;
        return count == 0 ? 1 : count;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using var bgBrush = new SolidBrush(Theme.BgDark);
        using var panelBrush = new SolidBrush(Theme.BgPanel);
        using var borderPen = new Pen(Theme.Border, 1);
        using var goldBrush = new SolidBrush(Theme.Gold);
        using var whiteBrush = new SolidBrush(Theme.TextPrimary);
        using var mutedBrush = new SolidBrush(Theme.TextMuted);
        using var greenBrush = new SolidBrush(Theme.LootGreen);
        using var redBrush = new SolidBrush(Theme.Danger);

        g.FillRectangle(bgBrush, ClientRectangle);
        g.FillRectangle(panelBrush, 1, 1, Width - 2, 23);
        g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

        int yAfterMain = IsTrainingMode
            ? PaintTrainingMode(g, borderPen, goldBrush, whiteBrush, mutedBrush, greenBrush, redBrush)
            : PaintHuntMode(g, borderPen, goldBrush, whiteBrush, mutedBrush, greenBrush, redBrush);

        if (_timers.Count > 0)
            PaintActiveTimers(g, yAfterMain, borderPen, goldBrush);
    }

    private void PaintActiveTimers(Graphics g, int y, Pen borderPen, Brush goldBrush)
    {
        g.DrawLine(borderPen, 8, y, Width - 8, y);
        y += 5;

        g.DrawString("TIMERS (LUZ / MAGIAS / ANÉIS)", Theme.FontSmall, goldBrush, 8, y);
        y += 16;

        int barW = Width - 16;
        foreach (var t in _timers.Take(4))
        {
            Color fill;
            Color back;
            if (t.IsExpired)
            {
                fill = Theme.HpRed;
                back = Theme.HpBack;
            }
            else if (t.IsWarning)
            {
                fill = Color.FromArgb(208, 130, 24);
                back = Color.FromArgb(62, 42, 16);
            }
            else
            {
                (fill, back) = t.Category switch
                {
                    "Luz" => (Color.FromArgb(182, 140, 34), Color.FromArgb(50, 40, 18)),
                    "Magia" => (Color.FromArgb(116, 86, 224), Color.FromArgb(36, 28, 66)),
                    _ => (Color.FromArgb(38, 152, 128), Color.FromArgb(18, 48, 44))
                };
            }

            string timeStr = t.IsExpired
                ? "RENOVAR!"
                : $"{(int)t.Remaining.TotalMinutes:00}:{t.Remaining.Seconds:00}";
            string text = $"{t.Label}  •  {timeStr}";
            DrawBar(g, 8, y, barW, 16, t.IsExpired ? 100 : t.PercentRemaining, fill, back, text);
            y += 19;
        }
    }

    private int PaintTrainingMode(
        Graphics g, Pen borderPen, Brush goldBrush, Brush whiteBrush, Brush mutedBrush, Brush greenBrush, Brush redBrush)
    {
        var t = _trainSnap;
        string timerText = t is null ? "00:00:00"
            : $"{(int)t.Elapsed.TotalHours:00}:{t.Elapsed.Minutes:00}:{t.Elapsed.Seconds:00}";

        g.DrawString("TIBIANTISLYZER • TREINO", Theme.FontSmall, goldBrush, 8, 5);
        string status = !_vitals.WindowFound ? "Sem janela"
            : _vitals.WindowMinimized ? "Minimizado"
            : t is { IsPausedByUser: true } ? $"{timerText} [PAUSA]"
            : _clickThrough ? $"{timerText} [LOCK]" : timerText;
        DrawRight(g, status, Theme.FontSmall, mutedBrush, Width - 8, 5);

        int y = 28;
        int barW = Width - 16;

        DrawBar(g, 8, y, barW, 19, _vitals.HpPercent, Theme.HpRed, Theme.HpBack,
            FormatBarLabel("HP", _vitals.HpNumber, _vitals.HpPercent));
        y += 23;

        string mpLabel = FormatBarLabel("MP", _vitals.ManaNumber, _vitals.ManaPercent);
        if (t is { ManaReadyForSpell: true })
            mpLabel += $" • {t.ManaSpellText}!";
        DrawBar(g, 8, y, barW, 19, _vitals.ManaPercent,
            t is { ManaReadyForSpell: true } ? Color.FromArgb(42, 160, 235) : Theme.ManaBlue,
            Theme.ManaBack, mpLabel);
        y += 23;

        g.DrawLine(borderPen, 8, y, Width - 8, y);
        y += 6;

        bool compact = _configService.Config.OverlayCompactMode;
        var skills = new List<(SkillProgressSnapshot Skill, Color Fill, Color Back)>();
        if (t is not null)
        {
            if (t.PrimarySkill.IsCalibrated || t.PrimarySkill.CurrentPercent.HasValue)
                skills.Add((t.PrimarySkill, Color.FromArgb(46, 168, 92), Color.FromArgb(20, 52, 34)));
            if (t.ShieldingSkill.IsCalibrated || t.ShieldingSkill.CurrentPercent.HasValue)
                skills.Add((t.ShieldingSkill, Color.FromArgb(38, 152, 138), Color.FromArgb(18, 48, 46)));
            if (t.MagicSkill.IsCalibrated || t.MagicSkill.CurrentPercent.HasValue)
                skills.Add((t.MagicSkill, Color.FromArgb(124, 92, 235), Color.FromArgb(38, 28, 68)));
        }

        if (skills.Count == 0)
        {
            g.DrawString("Calibre as barras na aba Treino", Theme.FontBold, goldBrush, 10, y + 4);
            g.DrawString("1 clique na barra verde de Ataque / Shielding", Theme.FontSmall, mutedBrush, 10, y + 22);
            y += compact ? 38 : 54;
        }
        else
        {
            foreach (var (sk, fill, back) in skills)
            {
                string lvlText = sk.CurrentLevel.HasValue ? $"{sk.Label} {sk.CurrentLevel.Value}" : sk.Label;
                g.DrawString(lvlText, Theme.FontBold, whiteBrush, 8, y);

                string rightMeta = sk.MeasuredPercentPerHour.HasValue
                    ? $"+{sk.SessionGainPercent:0.#}% • {sk.MeasuredPercentPerHour.Value:0.#}%/h"
                    : sk.SessionGainPercent > 0 ? $"+{sk.SessionGainPercent:0.#}%" : "";
                if (!string.IsNullOrEmpty(rightMeta))
                    DrawRight(g, rightMeta, Theme.FontSmall, greenBrush, Width - 8, y + 1);
                y += 17;

                string barText = sk.CurrentPercent.HasValue
                    ? $"{sk.CurrentPercent.Value:0.#}%  (falta {Math.Max(0, 100.0 - sk.CurrentPercent.Value):0.#}%)"
                    : "Abra a janela Skills";
                DrawBar(g, 8, y, barW, 17, sk.CurrentPercent, fill, back, barText);
                y += 19;

                if (!compact)
                {
                    string nextLvl = sk.CurrentLevel.HasValue ? $"Próx. {sk.CurrentLevel.Value + 1}" : "Próx. skill";
                    string etaStr = sk.EstimatedTimeToNext.HasValue
                        ? FormatEta(sk.EstimatedTimeToNext.Value, sk.EtaIsMeasured)
                        : "--";
                    g.DrawString($"{nextLvl}: ETA {etaStr}", Theme.FontSmall, mutedBrush, 10, y);
                    y += 18;
                }
                else
                {
                    y += 2;
                }
            }
        }

        g.DrawLine(borderPen, 8, y, Width - 8, y);
        y += 6;

        string targetTxt = t is null || !t.BattleListCalibrated ? "ALVO: --"
            : t.HasTarget ? "ALVO: OK" : "SEM ALVO!";
        Brush targetBrush = t is null || !t.BattleListCalibrated ? mutedBrush
            : t.HasTarget ? greenBrush : redBrush;

        string foodTxt = t is { NeedsFood: true } ? "COMER!" : "COMIDA: OK";
        Brush foodBrush = t is { NeedsFood: true } ? goldBrush : greenBrush;

        string idleTxt = t is null ? "IDLE --"
            : t.IsIdleAlert ? $"VIRAR! {(int)t.IdleDuration.TotalMinutes:00}:{t.IdleDuration.Seconds:00}"
            : $"IDLE {(int)t.IdleDuration.TotalMinutes:00}:{t.IdleDuration.Seconds:00}";
        Brush idleBrush = t is { IsIdleAlert: true } ? redBrush : mutedBrush;

        g.DrawString(targetTxt, Theme.FontSmall, targetBrush, 8, y);
        var foodSz = g.MeasureString(foodTxt, Theme.FontSmall);
        g.DrawString(foodTxt, Theme.FontSmall, foodBrush, (Width - foodSz.Width) / 2f, y);
        DrawRight(g, idleTxt, Theme.FontSmall, idleBrush, Width - 8, y);
        return y + 19;
    }

    private int PaintHuntMode(
        Graphics g, Pen borderPen, Brush goldBrush, Brush whiteBrush, Brush mutedBrush, Brush greenBrush, Brush redBrush)
    {
        var snap = _huntSnap;
        var t = _trainSnap;
        string timerText = snap is null ? "00:00:00"
            : $"{(int)snap.Elapsed.TotalHours:00}:{snap.Elapsed.Minutes:00}:{snap.Elapsed.Seconds:00}";

        string headerLeft = t is { NeedsFood: true } ? "TIBIANTISLYZER • COMER!" : "TIBIANTISLYZER • HUNT";
        g.DrawString(headerLeft, Theme.FontSmall, goldBrush, 8, 5);
        string status = !_vitals.WindowFound ? "Sem janela"
            : _vitals.WindowMinimized ? "Minimizado"
            : snap is { IsPausedByUser: true } ? $"{timerText} [PAUSA]"
            : _clickThrough ? $"{timerText} [LOCK]" : timerText;
        DrawRight(g, status, Theme.FontSmall, mutedBrush, Width - 8, 5);

        int y = 28;
        int barW = Width - 16;

        DrawBar(g, 8, y, barW, 19, _vitals.HpPercent, Theme.HpRed, Theme.HpBack,
            FormatBarLabel("HP", _vitals.HpNumber, _vitals.HpPercent));
        y += 23;

        string mpLabel = FormatBarLabel("MP", _vitals.ManaNumber, _vitals.ManaPercent);
        if (t is { ManaReadyForSpell: true })
            mpLabel += $" • {t.ManaSpellText}!";
        DrawBar(g, 8, y, barW, 19, _vitals.ManaPercent,
            t is { ManaReadyForSpell: true } ? Color.FromArgb(42, 160, 235) : Theme.ManaBlue,
            Theme.ManaBack, mpLabel);
        y += 23;

        ComputeLevelProgress(_vitals.CurrentExp, snap?.ExpPerHour ?? 0,
            out double? lvlPct, out string lvlBarText, out string nextLvlSubtext);

        DrawBar(g, 8, y, barW, 19, lvlPct, Color.FromArgb(186, 138, 32), Color.FromArgb(48, 39, 20), lvlBarText);
        y += 21;

        g.DrawString(nextLvlSubtext, Theme.FontSmall, mutedBrush, 8, y);
        y += 17;

        g.DrawLine(borderPen, 8, y, Width - 8, y);
        y += 6;

        double xph = snap?.ExpPerHour ?? 0;
        long totalExp = snap?.TotalExp ?? 0;
        long lootGp = snap?.TotalLootGp ?? 0;
        long supGp = snap?.TotalSuppliesGp ?? 0;
        long balGp = snap?.BalanceGp ?? 0;
        double profHour = snap?.ProfitPerHour ?? 0;
        int totalKills = snap?.TotalKills ?? 0;

        bool compact = _configService.Config.OverlayCompactMode;
        if (compact)
        {
            g.DrawString($"{FormatCompact(xph)} XP/h", Theme.FontBold, goldBrush, 8, y);
            DrawRight(g, $"{totalKills} kills", Theme.FontSmall, mutedBrush, Width - 8, y + 1);
            y += 18;

            g.DrawString($"Loot: {FormatCompact(lootGp)} gp", Theme.FontSmall, greenBrush, 8, y + 1);
            var balBrush = balGp >= 0 ? greenBrush : redBrush;
            DrawRight(g, $"{(balGp >= 0 ? "+" : "")}{FormatCompact(balGp)} gp", Theme.FontBold, balBrush, Width - 8, y);
            return y + 20;
        }

        g.DrawString("XP/h:", Theme.FontSmall, mutedBrush, 8, y + 1);
        g.DrawString($"{FormatCompact(xph)}/h", Theme.FontBold, goldBrush, 46, y);
        DrawRight(g, $"XP: +{FormatCompact(totalExp)}", Theme.FontSmall, whiteBrush, Width - 8, y + 1);
        y += 19;

        g.DrawString($"Loot: {FormatCompact(lootGp)} gp", Theme.FontSmall, greenBrush, 8, y);
        DrawRight(g, $"Sup: {FormatCompact(supGp)} gp", Theme.FontSmall, redBrush, Width - 8, y);
        y += 18;

        var netBrush = balGp >= 0 ? greenBrush : redBrush;
        string sign = balGp >= 0 ? "+" : "";
        g.DrawString($"Lucro: {sign}{FormatCompact(balGp)} gp", Theme.FontBold, netBrush, 8, y);
        string pphSign = profHour >= 0 ? "+" : "";
        DrawRight(g, $"({pphSign}{FormatCompact(profHour)} gp/h)", Theme.FontSmall, mutedBrush, Width - 8, y + 1);
        y += 20;

        g.DrawLine(borderPen, 8, y, Width - 8, y);
        y += 5;

        g.DrawString($"MONSTROS MORTOS ({totalKills})", Theme.FontSmall, goldBrush, 8, y);
        y += 17;

        var kills = snap?.KillsByCreature.OrderByDescending(k => k.Value).Take(4).ToList();
        if (kills is null || kills.Count == 0)
        {
            g.DrawString("Nenhum monstro morto ainda", Theme.FontSmall, mutedBrush, 10, y);
            y += 16;
        }
        else
        {
            foreach (var kv in kills)
            {
                g.DrawString($"• {Truncate(kv.Key, 24)}", Theme.FontSmall, whiteBrush, 10, y);
                DrawRight(g, $"x{kv.Value:N0}", Theme.FontSmall, goldBrush, Width - 8, y);
                y += 16;
            }
        }

        y += 4;
        g.DrawLine(borderPen, 8, y, Width - 8, y);
        y += 5;

        g.DrawString("LOOTS DA HUNT", Theme.FontSmall, goldBrush, 8, y);
        y += 17;

        int minRare = _configService.Config.RareLootMinValueGp;
        var loots = snap?.LootedItems
            .OrderByDescending(k => (long)k.Value * _db.GetItemPrice(k.Key))
            .Take(4)
            .ToList();

        if (loots is null || loots.Count == 0)
        {
            g.DrawString("Dê Look num item ou calibre a Gold BP", Theme.FontSmall, mutedBrush, 10, y);
            y += 16;
        }
        else
        {
            foreach (var kv in loots)
            {
                int unit = _db.GetItemPrice(kv.Key);
                long val = (long)kv.Value * unit;
                bool rare = _db.IsRareItem(kv.Key, minRare) || val >= minRare;
                string label = kv.Value > 1 ? $"{kv.Value:N0}x {kv.Key}" : kv.Key;
                g.DrawString($"• {Truncate(label, 22)}", Theme.FontSmall, rare ? goldBrush : whiteBrush, 10, y);
                DrawRight(g, $"{FormatCompact(val)} gp", Theme.FontSmall, rare ? goldBrush : greenBrush, Width - 8, y);
                y += 16;
            }
        }

        return y + 4;
    }

    private static string FormatEta(TimeSpan ts, bool isMeasured)
    {
        string prefix = isMeasured ? "" : "~";
        if (ts.TotalHours >= 999) return $"{prefix}>999h";
        if (ts.TotalHours >= 1) return $"{prefix}{(int)ts.TotalHours}h {ts.Minutes:00}m";
        return $"{prefix}{Math.Max(1, ts.Minutes)}m";
    }

    private static void ComputeLevelProgress(
        long? currentExp, double expPerHour,
        out double? percent, out string barText, out string subtext)
    {
        if (!currentExp.HasValue || currentExp.Value < 0)
        {
            percent = null;
            barText = "Level: -- (calibre Skills XP)";
            subtext = "Próx. Lvl: --";
            return;
        }

        long exp = currentExp.Value;
        int lvl = Tibia74Calculators.LevelForExp(exp);
        long lvlStart = Tibia74Calculators.ExpForLevel(lvl);
        long lvlNext = Tibia74Calculators.ExpForLevel(lvl + 1);
        long span = Math.Max(1, lvlNext - lvlStart);
        long remaining = Math.Max(0, lvlNext - exp);
        double pct = Math.Clamp(100.0 * (exp - lvlStart) / span, 0, 100);

        percent = pct;
        barText = $"Lvl {lvl}  ({pct:0.#}%)";

        var eta = Tibia74Calculators.EstimateTimeToLevel(remaining, expPerHour);
        string etaStr = eta.HasValue
            ? (eta.Value.TotalHours >= 100 ? ">99h" : $"{(int)eta.Value.TotalHours}h {eta.Value.Minutes:00}m")
            : "--";
        subtext = $"Próx. Lvl {lvl + 1}: {FormatCompact(remaining)} XP  •  ETA: {etaStr}";
    }

    private static void DrawBar(Graphics g, int x, int y, int w, int h, double? pct, Color fill, Color back, string text)
    {
        using var backBrush = new SolidBrush(back);
        using var borderPen = new Pen(Theme.Border, 1);
        g.FillRectangle(backBrush, x, y, w, h);

        if (pct.HasValue)
        {
            int fillW = (int)Math.Round(w * Math.Clamp(pct.Value, 0, 100) / 100.0);
            if (fillW > 0)
            {
                using var fillBrush = new SolidBrush(fill);
                g.FillRectangle(fillBrush, x, y, fillW, h);
            }
        }

        g.DrawRectangle(borderPen, x, y, w - 1, h - 1);

        var sz = g.MeasureString(text, Theme.FontSmall);
        using var textBrush = new SolidBrush(Color.White);
        g.DrawString(text, Theme.FontSmall, textBrush, x + (w - sz.Width) / 2f, y + (h - sz.Height) / 2f);
    }

    private static void DrawRight(Graphics g, string text, Font font, Brush brush, int rightX, int y)
    {
        var sz = g.MeasureString(text, font);
        g.DrawString(text, font, brush, rightX - sz.Width, y);
    }

    private static string Truncate(string s, int maxLen) =>
        s.Length <= maxLen ? s : s[..(maxLen - 1)] + "…";

    private static string FormatBarLabel(string prefix, int? number, double? pct)
    {
        if (number.HasValue && pct.HasValue)
            return $"{prefix}: {number.Value} ({Math.Round(pct.Value)}%)";
        if (pct.HasValue)
            return $"{prefix}: {Math.Round(pct.Value)}%";
        return $"{prefix}: --";
    }

    private static string FormatCompact(double val)
    {
        double abs = Math.Abs(val);
        if (abs >= 1_000_000) return $"{val / 1_000_000.0:0.##}kk";
        if (abs >= 1_000) return $"{val / 1_000.0:0.#}k";
        return $"{Math.Round(val):N0}";
    }
}
