using System.Drawing;
using Tibiantislyzer.Capture;
using Tibiantislyzer.Data;
using Tibiantislyzer.Models;
using Tibiantislyzer.Services;

namespace Tibiantislyzer.UI;

public sealed class MainForm : Form
{
    private readonly ConfigService _configService;
    private readonly Tibia74Database _db;
    private readonly MonitorEngine _engine;
    private readonly HudOverlayForm _overlay;
    private readonly string _huntsDir;
    private readonly System.Windows.Forms.Timer _uiTimer;

    // Hunt Analyser controls
    private Label _lblTimer = null!;
    private Label _lblExpHour = null!;
    private Label _lblTotalExp = null!;
    private Label _lblLootGp = null!;
    private Label _lblSuppliesGp = null!;
    private Label _lblBalanceGp = null!;
    private Label _lblKills = null!;
    private Label _lblDamage = null!;
    private Label _lblVitalsStatus = null!;
    private Button _btnStartPause = null!;
    private CheckBox _chkQuickLookToLoot = null!;
    private FlowLayoutPanel _quickLootBar = null!;
    private string _lastQuickLootSignature = "";
    private ListView _lvLoot = null!;
    private ListView _lvKills = null!;
    private ListBox _lbRecentLogs = null!;

    // Wiki controls
    private TextBox _txtWikiSearch = null!;
    private ListView _lvCreatures = null!;
    private ListView _lvItems = null!;
    private TextBox _txtCustomPrice = null!;

    // Settings / Calibration labels
    private Label _lblCalibWindow = null!;
    private Label _lblCalibHp = null!;
    private Label _lblCalibMana = null!;
    private Label _lblCalibExp = null!;
    private Label _lblCalibLog = null!;
    private Label _lblCalibGoldBp = null!;
    private CheckBox _chkSettingsLookToLoot = null!;

    // Training tab controls
    private Button _btnOverlayMode = null!;
    private Button _btnTrainStartPause = null!;
    private Label _lblTrainTimer = null!;
    private Label _lblTrainPrimary = null!;
    private Label _lblTrainShield = null!;
    private Label _lblTrainMagic = null!;
    private Label _lblTrainTarget = null!;
    private Label _lblTrainFood = null!;
    private Label _lblTrainIdle = null!;
    private Label _lblTrainPace = null!;
    private Label _lblCalibPrimSkill = null!;
    private Label _lblCalibShieldSkill = null!;
    private Label _lblCalibMagicSkill = null!;
    private Label _lblCalibBattleList = null!;

    // Timers tab controls (presetId -> live status label)
    private readonly Dictionary<string, Label> _timerStatusLabels = new(StringComparer.OrdinalIgnoreCase);

    private bool _isCalibrating;
    private long _lastRenderedSessionVersion = -1;

    public MainForm(ConfigService configService, Tibia74Database db, MonitorEngine engine, string baseDir)
    {
        _configService = configService;
        _db = db;
        _engine = engine;
        _huntsDir = Path.Combine(baseDir, "hunts");
        _overlay = new HudOverlayForm(configService, db);

        Text = "Tibiantislyzer — Companion Passivo para Tibia 7.4 / Tibiantis";
        Size = new Size(980, 680);
        MinimumSize = new Size(860, 580);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.BgDark;
        ForeColor = Theme.TextPrimary;
        Font = Theme.FontUi;

        BuildLayout();
        WireEngineEvents();

        _uiTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _uiTimer.Tick += (_, _) =>
        {
            RefreshHuntStats();
            SyncOverlayVisibility();
        };
        _uiTimer.Start();

        if (_configService.Config.OverlayEnabled)
            _overlay.ShowTopMostNoActivate();

        Activated += (_, _) => SyncOverlayVisibility();
        Deactivate += (_, _) => SafeUiInvoke(SyncOverlayVisibility);

        RefreshCalibrationLabels();
        RefreshWikiLists("");
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _engine.Start();
    }

    private void BuildLayout()
    {
        // Top status bar
        var topBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 44,
            BackColor = Theme.BgPanel,
            Padding = new Padding(12, 8, 12, 8)
        };

        var lblTitle = new Label
        {
            Text = "TIBIANTISLYZER",
            Font = Theme.FontTitle,
            ForeColor = Theme.Gold,
            AutoSize = true,
            Location = new Point(12, 11)
        };

        _lblVitalsStatus = new Label
        {
            Text = "Aguardando janela do Tibiantis (aba Calibração & Alertas)",
            Font = Theme.FontUi,
            ForeColor = Theme.TextMuted,
            AutoSize = true,
            Location = new Point(170, 13)
        };

        var rightButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = Theme.BgPanel,
            Padding = new Padding(0, 0, 0, 0)
        };

        _btnOverlayMode = new Button
        {
            Size = new Size(122, 28),
            Margin = new Padding(0, 0, 6, 0)
        };
        UpdateOverlayModeButtonStyle();
        _btnOverlayMode.Click += (_, _) =>
        {
            bool nextTrain = !_configService.Config.OverlayMode.Equals("training", StringComparison.OrdinalIgnoreCase);
            SetOverlayMode(nextTrain ? "training" : "hunt");
        };

        var btnToggleOverlay = new Button
        {
            Text = "Overlay HUD",
            Size = new Size(105, 28),
            Margin = new Padding(0)
        };
        Theme.StyleButton(btnToggleOverlay, Theme.Accent);
        btnToggleOverlay.Click += (_, _) =>
        {
            _configService.Config.OverlayEnabled = !_configService.Config.OverlayEnabled;
            _configService.Save();
            SyncOverlayVisibility();
        };

        rightButtons.Controls.AddRange([_btnOverlayMode, btnToggleOverlay]);
        topBar.Controls.AddRange([lblTitle, _lblVitalsStatus, rightButtons]);

        _overlay.ModeToggleRequested += () =>
        {
            bool nextTrain = !_configService.Config.OverlayMode.Equals("training", StringComparison.OrdinalIgnoreCase);
            SetOverlayMode(nextTrain ? "training" : "hunt");
        };

        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = Theme.FontBold
        };

        var tabHunt = new TabPage("Hunt Analyser") { BackColor = Theme.BgDark, ForeColor = Theme.TextPrimary, Padding = new Padding(10) };
        var tabTrain = new TabPage("Treino") { BackColor = Theme.BgDark, ForeColor = Theme.TextPrimary, Padding = new Padding(10) };
        var tabTimers = new TabPage("Timers (Luz / Anéis)") { BackColor = Theme.BgDark, ForeColor = Theme.TextPrimary, Padding = new Padding(10) };
        var tabWiki = new TabPage("Wiki & Calculadoras 7.4") { BackColor = Theme.BgDark, ForeColor = Theme.TextPrimary, Padding = new Padding(10) };
        var tabConfig = new TabPage("Calibração & Alertas") { BackColor = Theme.BgDark, ForeColor = Theme.TextPrimary, Padding = new Padding(10) };

        BuildHuntTab(tabHunt);
        BuildTrainingTab(tabTrain);
        BuildTimersTab(tabTimers);
        BuildWikiTab(tabWiki);
        BuildConfigTab(tabConfig);

        tabs.TabPages.AddRange([tabHunt, tabTrain, tabTimers, tabWiki, tabConfig]);

        Controls.Add(tabs);
        Controls.Add(topBar);
    }

    private void SetOverlayMode(string mode)
    {
        _configService.Config.OverlayMode = mode;
        _configService.Save();
        UpdateOverlayModeButtonStyle();
        _overlay.RefreshMode();
        RefreshHuntStats();
    }

    private void UpdateOverlayModeButtonStyle()
    {
        bool training = _configService.Config.OverlayMode.Equals("training", StringComparison.OrdinalIgnoreCase);
        _btnOverlayMode.Text = training ? "Modo: Treino" : "Modo: Hunt";
        Theme.StyleButton(_btnOverlayMode, training ? Color.FromArgb(38, 128, 86) : Color.FromArgb(140, 102, 26));
    }

    private void SyncOverlayVisibility()
    {
        if (IsDisposed || _overlay.IsDisposed || _isCalibrating)
            return;

        var cfg = _configService.Config;
        if (!cfg.OverlayEnabled)
        {
            if (_overlay.Visible) _overlay.Hide();
            return;
        }

        if (!cfg.OverlayOnlyWhenGameFocused)
        {
            _overlay.ShowTopMostNoActivate();
            return;
        }

        IntPtr fg = NativeWin32.GetForegroundWindow();
        bool appFocused = false;
        if (fg != IntPtr.Zero)
        {
            if ((IsHandleCreated && fg == Handle) || (_overlay.IsHandleCreated && fg == _overlay.Handle))
            {
                appFocused = true;
            }
            else
            {
                NativeWin32.GetWindowThreadProcessId(fg, out uint fgPid);
                appFocused = fgPid != 0 && fgPid == (uint)Environment.ProcessId;
            }
        }

        bool gameFocused = _engine.IsForegroundWindowGame(fg);
        bool shouldShow = gameFocused || appFocused;

        if (shouldShow)
            _overlay.ShowTopMostNoActivate();
        else if (_overlay.Visible)
            _overlay.Hide();
    }

    private void BuildTrainingTab(TabPage page)
    {
        var cfg = _configService.Config;

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 42,
            BackColor = Theme.BgDark,
            Padding = new Padding(0, 4, 0, 4)
        };

        _btnTrainStartPause = new Button { Text = "▶ Iniciar Treino", Size = new Size(125, 30) };
        Theme.StyleButton(_btnTrainStartPause, Color.FromArgb(34, 120, 80));
        _btnTrainStartPause.Click += (_, _) =>
        {
            if (_engine.Training.IsRunning) _engine.Training.Pause();
            else _engine.Training.Start();
            RefreshHuntStats();
        };

        var btnTrainReset = new Button { Text = "↻ Zerar", Size = new Size(85, 30) };
        Theme.StyleButton(btnTrainReset);
        btnTrainReset.Click += (_, _) =>
        {
            _engine.Training.Reset();
            RefreshHuntStats();
        };

        var btnTrainSim = new Button { Text = "⚡ Simular Treino", Size = new Size(125, 30) };
        Theme.StyleButton(btnTrainSim, Color.FromArgb(80, 62, 130));
        btnTrainSim.Click += (_, _) =>
        {
            SetOverlayMode("training");
            _engine.Training.InjectSimulation();
            RefreshHuntStats();
        };

        var btnUseOverlay = new Button { Text = "Usar Overlay Treino", Size = new Size(140, 30) };
        Theme.StyleButton(btnUseOverlay, Theme.Accent);
        btnUseOverlay.Click += (_, _) => SetOverlayMode("training");

        var cmbVoc = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 92, Margin = new Padding(10, 5, 4, 0) };
        cmbVoc.Items.AddRange(["Knight", "Paladin", "Sorcerer", "Druid"]);
        int vocIdx = cmbVoc.FindStringExact(cfg.TrainingVocation);
        cmbVoc.SelectedIndex = vocIdx >= 0 ? vocIdx : 0;
        cmbVoc.SelectedIndexChanged += (_, _) =>
        {
            cfg.TrainingVocation = cmbVoc.SelectedItem?.ToString() ?? "Knight";
            _configService.Save();
            RefreshHuntStats();
        };

        var cmbKind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 88, Margin = new Padding(4, 5, 4, 0) };
        cmbKind.Items.AddRange(["Melee", "Distance"]);
        int kindIdx = cmbKind.FindStringExact(cfg.PrimarySkillKind);
        cmbKind.SelectedIndex = kindIdx >= 0 ? kindIdx : 0;
        cmbKind.SelectedIndexChanged += (_, _) =>
        {
            cfg.PrimarySkillKind = cmbKind.SelectedItem?.ToString() ?? "Melee";
            _engine.Training.ConfigureSkillTypes(cfg.PrimarySkillKind);
            _configService.Save();
            RefreshHuntStats();
        };

        toolbar.Controls.AddRange([_btnTrainStartPause, btnTrainReset, btnTrainSim, btnUseOverlay, cmbVoc, cmbKind]);

        // Stat cards (2 rows x 4 cols)
        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 160,
            ColumnCount = 4,
            RowCount = 2,
            Padding = new Padding(0, 4, 0, 8)
        };
        for (int c = 0; c < 4; c++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        cards.Controls.Add(MakeStatCard("TEMPO DE TREINO", out _lblTrainTimer, "00:00:00", Theme.TextPrimary), 0, 0);
        cards.Controls.Add(MakeStatCard("SKILL ATAQUE", out _lblTrainPrimary, "--", Theme.LootGreen), 1, 0);
        cards.Controls.Add(MakeStatCard("SHIELDING", out _lblTrainShield, "--", Color.FromArgb(64, 210, 195)), 2, 0);
        cards.Controls.Add(MakeStatCard("MAGIC LEVEL", out _lblTrainMagic, "--", Color.FromArgb(165, 130, 255)), 3, 0);

        cards.Controls.Add(MakeStatCard("RITMO / ETA", out _lblTrainPace, "--", Theme.Gold), 0, 1);
        cards.Controls.Add(MakeStatCard("ALVO (BATTLE LIST)", out _lblTrainTarget, "Não calibrado", Theme.TextMuted), 1, 1);
        cards.Controls.Add(MakeStatCard("COMIDA / REGEN", out _lblTrainFood, "OK", Theme.LootGreen), 2, 1);
        cards.Controls.Add(MakeStatCard("ANTI-IDLE (VIRAR)", out _lblTrainIdle, "00:00", Theme.TextPrimary), 3, 1);

        // Smaller font for multi-line training cards
        _lblTrainPrimary.Font = Theme.FontBold;
        _lblTrainShield.Font = Theme.FontBold;
        _lblTrainMagic.Font = Theme.FontBold;
        _lblTrainPace.Font = Theme.FontSmall;
        _lblTrainTarget.Font = Theme.FontBold;
        _lblTrainFood.Font = Theme.FontBold;

        // Bottom split: Left = Skill Calibration | Right = Training Alerts
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));

        var grpSkillCalib = new GroupBox { Text = "Calibrar Barras de Treino (Janela Skills & Battle List)", ForeColor = Theme.Gold, Dock = DockStyle.Fill, Padding = new Padding(12) };
        var skillFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };

        var btnCalPrim = new Button { Text = "1. Calibrar Barra de Ataque (Sword/Axe/Club/Dist)", Size = new Size(320, 32) };
        Theme.StyleButton(btnCalPrim, Color.FromArgb(35, 115, 72));
        btnCalPrim.Click += (_, _) => CalibrateSkillBar("primary", "Ataque (Sword/Axe/Club/Distance)");
        _lblCalibPrimSkill = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 2, 0, 8) };

        var btnCalShield = new Button { Text = "2. Calibrar Barra de Shielding (Skills)", Size = new Size(320, 32) };
        Theme.StyleButton(btnCalShield, Color.FromArgb(30, 105, 100));
        btnCalShield.Click += (_, _) => CalibrateSkillBar("shielding", "Shielding");
        _lblCalibShieldSkill = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 2, 0, 8) };

        var btnCalMagic = new Button { Text = "3. Calibrar Barra de Magic Level (opcional)", Size = new Size(320, 32) };
        Theme.StyleButton(btnCalMagic, Color.FromArgb(78, 56, 145));
        btnCalMagic.Click += (_, _) => CalibrateSkillBar("magic", "Magic Level");
        _lblCalibMagicSkill = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 2, 0, 8) };

        var btnCalBattle = new Button { Text = "4. Calibrar Área da Battle List (Alvo vermelho)", Size = new Size(320, 32) };
        Theme.StyleButton(btnCalBattle, Color.FromArgb(135, 48, 48));
        btnCalBattle.Click += (_, _) => CalibrateBattleList();
        _lblCalibBattleList = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 2, 0, 8) };

        skillFlow.Controls.AddRange([btnCalPrim, _lblCalibPrimSkill, btnCalShield, _lblCalibShieldSkill, btnCalMagic, _lblCalibMagicSkill, btnCalBattle, _lblCalibBattleList]);
        grpSkillCalib.Controls.Add(skillFlow);

        var grpTrainAlerts = new GroupBox { Text = "Avisos do Modo Treino (passivos)", ForeColor = Theme.Gold, Dock = DockStyle.Fill, Padding = new Padding(12) };
        var tAlertFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };

        var chkTargetLost = new CheckBox { Text = "Avisar se o alvo da Battle List sumir/morrer", Checked = cfg.TargetLostAlertEnabled, AutoSize = true, ForeColor = Theme.TextPrimary };
        chkTargetLost.CheckedChanged += (_, _) => { cfg.TargetLostAlertEnabled = chkTargetLost.Checked; _configService.Save(); };

        var chkFood = new CheckBox { Text = "Avisar Comida se HP/MP não subirem (min):", Checked = cfg.FoodAlertEnabled, AutoSize = true, ForeColor = Theme.TextPrimary };
        var numFood = new NumericUpDown { Minimum = 1, Maximum = 15, DecimalPlaces = 1, Increment = 0.5m, Value = (decimal)Math.Clamp(cfg.FoodAlertMinutes, 1.0, 15.0), Width = 60 };
        chkFood.CheckedChanged += (_, _) => { cfg.FoodAlertEnabled = chkFood.Checked; _configService.Save(); };
        numFood.ValueChanged += (_, _) => { cfg.FoodAlertMinutes = (double)numFood.Value; _configService.Save(); };

        var chkIdle = new CheckBox { Text = "Avisar Anti-Idle (min sem virar o boneco):", Checked = cfg.IdleAlertEnabled, AutoSize = true, ForeColor = Theme.TextPrimary };
        var numIdle = new NumericUpDown { Minimum = 2, Maximum = 14, DecimalPlaces = 1, Increment = 0.5m, Value = (decimal)Math.Clamp(cfg.IdleAlertMinutes, 2.0, 14.0), Width = 60 };
        chkIdle.CheckedChanged += (_, _) => { cfg.IdleAlertEnabled = chkIdle.Checked; _configService.Save(); };
        numIdle.ValueChanged += (_, _) => { cfg.IdleAlertMinutes = (double)numIdle.Value; _configService.Save(); };

        var txtSpell = new TextBox { Text = cfg.ManaSpellLabel, Width = 100, BackColor = Theme.BgPanel, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle };
        txtSpell.TextChanged += (_, _) => { cfg.ManaSpellLabel = txtSpell.Text.Trim(); _configService.Save(); };

        var lblTip = new Label
        {
            Text = "Dica: clique em qualquer ponto da barra verde do skill\nna janela Skills (mesmo na parte vazia) que o app\ndetecta a barra inteira e lê o nível acima dela.\nDeixe a janela Skills aberta durante o treino.",
            ForeColor = Theme.TextMuted,
            Font = Theme.FontSmall,
            AutoSize = true,
            Padding = new Padding(0, 12, 0, 0)
        };

        tAlertFlow.Controls.AddRange([
            chkTargetLost,
            MakeInlineRow("", chkFood, numFood),
            MakeInlineRow("", chkIdle, numIdle),
            MakeInlineRow("Texto destaque Mana:", txtSpell),
            lblTip
        ]);
        grpTrainAlerts.Controls.Add(tAlertFlow);

        bottom.Controls.Add(grpSkillCalib, 0, 0);
        bottom.Controls.Add(grpTrainAlerts, 1, 0);

        page.Controls.Add(bottom);
        page.Controls.Add(cards);
        page.Controls.Add(toolbar);
    }

    private void BuildTimersTab(TabPage page)
    {
        var cfg = _configService.Config;

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 42,
            BackColor = Theme.BgDark,
            Padding = new Padding(0, 4, 0, 4)
        };

        var btnStopAll = new Button { Text = "⏹ Parar Todos", Size = new Size(115, 30) };
        Theme.StyleButton(btnStopAll, Color.FromArgb(140, 46, 46));
        btnStopAll.Click += (_, _) =>
        {
            _engine.Timers.StopAll();
            RefreshHuntStats();
        };

        var btnTestTimer = new Button { Text = "⚡ Testar Alerta (12s)", Size = new Size(150, 30) };
        Theme.StyleButton(btnTestTimer, Color.FromArgb(80, 62, 130));
        btnTestTimer.Click += (_, _) =>
        {
            _engine.Timers.StartOrRestart("utevo_gran_lux", TimeSpan.FromSeconds(12));
            RefreshHuntStats();
        };

        var chkTimerAlert = new CheckBox { Text = "Alertas de Timer", Checked = cfg.TimerAlertsEnabled, AutoSize = true, ForeColor = Theme.TextPrimary, Padding = new Padding(10, 6, 0, 0) };
        chkTimerAlert.CheckedChanged += (_, _) => { cfg.TimerAlertsEnabled = chkTimerAlert.Checked; _configService.Save(); };

        var chkTimerPopup = new CheckBox { Text = "Popup", Checked = cfg.TimerPopupEnabled, AutoSize = true, ForeColor = Theme.TextPrimary, Padding = new Padding(6, 6, 0, 0) };
        chkTimerPopup.CheckedChanged += (_, _) => { cfg.TimerPopupEnabled = chkTimerPopup.Checked; _configService.Save(); };

        var chkAutoSpells = new CheckBox { Text = "Auto-detectar magias no Chat", Checked = cfg.AutoDetectSpellsInChat, AutoSize = true, ForeColor = Theme.LootGreen, Padding = new Padding(6, 6, 0, 0) };
        chkAutoSpells.CheckedChanged += (_, _) => { cfg.AutoDetectSpellsInChat = chkAutoSpells.Checked; _configService.Save(); };

        var lblWarn = new Label { Text = "Avisar (s):", AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(8, 8, 2, 0) };
        var numWarn = new NumericUpDown { Minimum = 5, Maximum = 180, Value = Math.Clamp(cfg.TimerWarnSeconds, 5, 180), Width = 58, Margin = new Padding(0, 5, 0, 0) };
        numWarn.ValueChanged += (_, _) => { cfg.TimerWarnSeconds = (int)numWarn.Value; _configService.Save(); };

        toolbar.Controls.AddRange([btnStopAll, btnTestTimer, chkTimerAlert, chkTimerPopup, chkAutoSpells, lblWarn, numWarn]);

        var infoBanner = new Label
        {
            Dock = DockStyle.Top,
            Height = 36,
            ForeColor = Theme.TextMuted,
            Font = Theme.FontSmall,
            Text = "100% passivo: os timers iniciam automaticamente quando você solta a magia no Default Chat, ao dar Look num anel equipado, clicando em ▶ abaixo ou escutando a hotkey (F1–F12) que VOCÊ aperta no Tibiantis (nada é enviado ao jogo)."
        };

        var scroll = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Theme.BgPanel,
            Padding = new Padding(10)
        };

        string[] hotkeyChoices = ["Nenhum", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12"];

        foreach (var group in TimerTracker.Presets.GroupBy(p => p.Category))
        {
            scroll.Controls.Add(new Label
            {
                Text = group.Key.ToUpperInvariant(),
                ForeColor = Theme.Gold,
                Font = Theme.FontBold,
                AutoSize = true,
                Padding = new Padding(0, 8, 0, 4)
            });

            foreach (var preset in group)
            {
                var row = new Panel
                {
                    Width = 860,
                    Height = 34,
                    BackColor = Theme.BgCard,
                    Margin = new Padding(0, 2, 0, 2),
                    Padding = new Padding(8, 4, 8, 4)
                };

                string durStr = preset.DurationSeconds >= 60
                    ? $"{preset.DurationSeconds / 60}m {(preset.DurationSeconds % 60):00}s"
                    : $"{preset.DurationSeconds}s";

                var lblName = new Label
                {
                    Text = $"{preset.Label} ({durStr})",
                    ForeColor = Theme.TextPrimary,
                    Font = Theme.FontBold,
                    AutoSize = false,
                    Size = new Size(255, 24),
                    Location = new Point(8, 7)
                };

                var lblStatus = new Label
                {
                    Text = "Inativo",
                    ForeColor = Theme.TextMuted,
                    Font = Theme.FontBold,
                    AutoSize = false,
                    Size = new Size(130, 24),
                    Location = new Point(270, 7)
                };
                _timerStatusLabels[preset.Id] = lblStatus;

                var btnStart = new Button { Text = "▶ Iniciar", Size = new Size(82, 26), Location = new Point(410, 4) };
                Theme.StyleButton(btnStart, Color.FromArgb(35, 115, 76));
                btnStart.Font = Theme.FontSmall;
                string pid = preset.Id;
                btnStart.Click += (_, _) =>
                {
                    _engine.Timers.StartOrRestart(pid);
                    RefreshHuntStats();
                };

                var btnStop = new Button { Text = "⏹ Parar", Size = new Size(74, 26), Location = new Point(498, 4) };
                Theme.StyleButton(btnStop);
                btnStop.Font = Theme.FontSmall;
                btnStop.Click += (_, _) =>
                {
                    _engine.Timers.Stop(pid);
                    RefreshHuntStats();
                };

                var lblHk = new Label
                {
                    Text = "Escutar tecla:",
                    ForeColor = Theme.TextMuted,
                    Font = Theme.FontSmall,
                    AutoSize = true,
                    Location = new Point(595, 9)
                };

                var cmbHk = new ComboBox
                {
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    Width = 90,
                    Location = new Point(682, 5)
                };
                cmbHk.Items.AddRange(hotkeyChoices);
                cfg.TimerHotkeys.TryGetValue(pid, out var currentKey);
                int idx = cmbHk.FindStringExact(string.IsNullOrWhiteSpace(currentKey) ? "Nenhum" : currentKey);
                cmbHk.SelectedIndex = idx >= 0 ? idx : 0;
                cmbHk.SelectedIndexChanged += (_, _) =>
                {
                    _engine.SetTimerHotkey(pid, cmbHk.SelectedItem?.ToString());
                };

                row.Controls.AddRange([lblName, lblStatus, btnStart, btnStop, lblHk, cmbHk]);
                scroll.Controls.Add(row);
            }
        }

        page.Controls.Add(scroll);
        page.Controls.Add(infoBanner);
        page.Controls.Add(toolbar);
    }

    private void BuildHuntTab(TabPage page)
    {
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 42,
            BackColor = Theme.BgDark,
            Padding = new Padding(0, 4, 0, 4)
        };

        _btnStartPause = new Button { Text = "▶ Iniciar Hunt", Size = new Size(120, 30) };
        Theme.StyleButton(_btnStartPause, Color.FromArgb(34, 120, 80));
        _btnStartPause.Click += (_, _) =>
        {
            if (_engine.Session.IsRunning) _engine.Session.Pause();
            else _engine.Session.Start();
            RefreshHuntStats();
        };

        var btnReset = new Button { Text = "↻ Zerar", Size = new Size(85, 30) };
        Theme.StyleButton(btnReset);
        btnReset.Click += (_, _) =>
        {
            _engine.Session.Reset();
            _engine.ResetExpBaseline();
            _engine.ResetGoldBaseline();
            RefreshHuntStats();
        };

        var btnSave = new Button { Text = "💾 Salvar JSON", Size = new Size(115, 30) };
        Theme.StyleButton(btnSave);
        btnSave.Click += (_, _) =>
        {
            _engine.Session.SaveToDirectory(_huntsDir);
            MessageBox.Show($"Hunt salva em:\n{_huntsDir}", "Tibiantislyzer", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };

        var btnAddLoot = new Button { Text = "+ Loot (7.4)", Size = new Size(100, 30) };
        Theme.StyleButton(btnAddLoot, Color.FromArgb(35, 105, 85));
        btnAddLoot.Click += (_, _) =>
        {
            string input = Microsoft.VisualBasic.Interaction.InputBox(
                "Item ou quantidade + item (ex.: 'dragon shield' ou '1200 gold coin'):", "Adicionar Loot Rápido", "dragon shield");
            if (string.IsNullOrWhiteSpace(input)) return;
            var parts = input.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            int qty = 1;
            string itemRaw = input.Trim();
            if (parts.Length == 2 && int.TryParse(parts[0], out int q) && q > 0)
            {
                qty = q;
                itemRaw = parts[1];
            }
            var known = _db.FindItem(itemRaw);
            string name = known?.Name ?? Tibia74Database.NormalizeItemName(itemRaw);
            _engine.Session.RecordLootItem(name, qty, _db.GetItemPrice(name), "Manual", isManualOrSim: true);
            RefreshHuntStats();
        };

        var btnAddSupply = new Button { Text = "+ Gasto (GP)", Size = new Size(105, 30) };
        Theme.StyleButton(btnAddSupply);
        btnAddSupply.Click += (_, _) =>
        {
            string input = Microsoft.VisualBasic.Interaction.InputBox(
                "Adicionar custo de supplies (ex.: 3000 para 1 BP de UH):", "Adicionar Supplies", "3000");
            if (long.TryParse(input.Trim(), out long gp) && gp > 0)
            {
                _engine.Session.AddManualSupplies(gp);
                RefreshHuntStats();
            }
        };

        var btnSimulate = new Button { Text = "⚡ Simular 7.4", Size = new Size(115, 30) };
        Theme.StyleButton(btnSimulate, Color.FromArgb(80, 62, 130));
        btnSimulate.Click += (_, _) =>
        {
            _engine.InjectSimulatedExpDelta(700); // Dragon XP delta from Skills window
            _engine.InjectSimulatedLogLine("You see a dragon shield (Def:31). It weighs 60.0 oz.");
            _engine.InjectSimulatedLogLine("You lose 118 hitpoints due to an attack by a dragon.");
            _engine.InjectSimulatedLogLine("You advanced from Level 41 to Level 42.");
        };

        var btnUseHuntOverlay = new Button { Text = "Usar Overlay Hunt", Size = new Size(132, 30) };
        Theme.StyleButton(btnUseHuntOverlay, Theme.Accent);
        btnUseHuntOverlay.Click += (_, _) => SetOverlayMode("hunt");

        _chkQuickLookToLoot = new CheckBox
        {
            Text = "Look → Loot",
            Checked = _configService.Config.AddLookedItemToLoot,
            AutoSize = true,
            ForeColor = Theme.Gold,
            Padding = new Padding(8, 6, 0, 0)
        };
        _chkQuickLookToLoot.CheckedChanged += (_, _) =>
        {
            _configService.Config.AddLookedItemToLoot = _chkQuickLookToLoot.Checked;
            _configService.Save();
            if (_chkSettingsLookToLoot is not null && _chkSettingsLookToLoot.Checked != _chkQuickLookToLoot.Checked)
                _chkSettingsLookToLoot.Checked = _chkQuickLookToLoot.Checked;
        };

        toolbar.Controls.AddRange([_btnStartPause, btnReset, btnSave, btnAddLoot, btnAddSupply, btnSimulate, btnUseHuntOverlay, _chkQuickLookToLoot]);

        // Quick-Loot 1-click bar (dynamically shows notable loot of the creature(s) you're killing)
        _quickLootBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 34,
            BackColor = Theme.BgPanel,
            Padding = new Padding(6, 4, 6, 4),
            WrapContents = false,
            AutoScroll = true
        };
        RebuildQuickLootBar(null);

        // Stat cards grid (2 rows x 4 cols)
        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 148,
            ColumnCount = 4,
            RowCount = 2,
            Padding = new Padding(0, 4, 0, 8)
        };
        for (int c = 0; c < 4; c++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        cards.Controls.Add(MakeStatCard("TEMPO DE HUNT", out _lblTimer, "00:00:00", Theme.TextPrimary), 0, 0);
        cards.Controls.Add(MakeStatCard("XP / HORA", out _lblExpHour, "0 XP/h", Theme.Gold), 1, 0);
        cards.Controls.Add(MakeStatCard("XP TOTAL", out _lblTotalExp, "0", Theme.TextPrimary), 2, 0);
        cards.Controls.Add(MakeStatCard("KILLS", out _lblKills, "0", Theme.TextPrimary), 3, 0);

        cards.Controls.Add(MakeStatCard("LOOT TOTAL", out _lblLootGp, "0 gp", Theme.LootGreen), 0, 1);
        cards.Controls.Add(MakeStatCard("SUPPLIES", out _lblSuppliesGp, "0 gp", Theme.Danger), 1, 1);
        cards.Controls.Add(MakeStatCard("LUCRO (BALANCE)", out _lblBalanceGp, "0 gp", Theme.LootGreen), 2, 1);
        cards.Controls.Add(MakeStatCard("DANO RECEBIDO", out _lblDamage, "0 HP", Theme.HpRed), 3, 1);

        // Bottom 3-column split: Loot | Kills | Server Log Feed
        var bottom = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 2
        };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24f));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));
        bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        bottom.Controls.Add(new Label { Text = "Loot da Hunt", ForeColor = Theme.Gold, Font = Theme.FontBold, Dock = DockStyle.Fill }, 0, 0);
        bottom.Controls.Add(new Label { Text = "Criaturas Mortas", ForeColor = Theme.Gold, Font = Theme.FontBold, Dock = DockStyle.Fill }, 1, 0);
        bottom.Controls.Add(new Label { Text = "Eventos da Hunt (Skills / Chat)", ForeColor = Theme.Gold, Font = Theme.FontBold, Dock = DockStyle.Fill }, 2, 0);

        _lvLoot = new ListView { Dock = DockStyle.Fill };
        Theme.StyleListView(_lvLoot);
        _lvLoot.Columns.Add("Item", 160);
        _lvLoot.Columns.Add("Qtd", 50);
        _lvLoot.Columns.Add("Unit", 65);
        _lvLoot.Columns.Add("Total GP", 85);

        _lvKills = new ListView { Dock = DockStyle.Fill };
        Theme.StyleListView(_lvKills);
        _lvKills.Columns.Add("Criatura", 140);
        _lvKills.Columns.Add("Kills", 60);

        _lbRecentLogs = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.BgPanel,
            ForeColor = Theme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.FontSmall
        };

        bottom.Controls.Add(_lvLoot, 0, 1);
        bottom.Controls.Add(_lvKills, 1, 1);
        bottom.Controls.Add(_lbRecentLogs, 2, 1);

        page.Controls.Add(bottom);
        page.Controls.Add(_quickLootBar);
        page.Controls.Add(cards);
        page.Controls.Add(toolbar);
    }

    private void RebuildQuickLootBar(IReadOnlyList<KeyValuePair<string, int>>? kills)
    {
        var topCreatureNames = kills?
            .OrderByDescending(k => k.Value)
            .SelectMany(k => k.Key.Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(2)
            .ToList() ?? new List<string>();

        string sig = string.Join("|", topCreatureNames);
        if (sig == _lastQuickLootSignature && _quickLootBar.Controls.Count > 0)
            return;
        _lastQuickLootSignature = sig;

        var suggestedItems = new List<string>();
        foreach (var cname in topCreatureNames)
        {
            var creature = _db.AllCreatures.FirstOrDefault(c => c.Name.Equals(cname, StringComparison.OrdinalIgnoreCase));
            if (creature is not null)
            {
                foreach (var loot in creature.NotableLoot)
                {
                    if (!loot.Equals("gold coin", StringComparison.OrdinalIgnoreCase) &&
                        !suggestedItems.Contains(loot, StringComparer.OrdinalIgnoreCase))
                        suggestedItems.Add(loot);
                }
            }
        }

        if (suggestedItems.Count == 0)
            suggestedItems.AddRange(["mace", "sword", "battle hammer", "double axe", "steel helmet", "plate armor", "dragon shield"]);

        _quickLootBar.SuspendLayout();
        _quickLootBar.Controls.Clear();
        _quickLootBar.Controls.Add(new Label
        {
            Text = topCreatureNames.Count > 0 ? $"Loot rápido ({topCreatureNames[0]}):" : "Loot rápido:",
            AutoSize = true,
            ForeColor = Theme.TextMuted,
            Font = Theme.FontSmall,
            Padding = new Padding(0, 5, 4, 0)
        });

        var btn100Gp = new Button { Text = "+100 gp", AutoSize = true, Height = 24, Padding = new Padding(4, 0, 4, 0) };
        Theme.StyleButton(btn100Gp, Color.FromArgb(115, 88, 24));
        btn100Gp.Font = Theme.FontSmall;
        btn100Gp.Click += (_, _) =>
        {
            _engine.Session.RecordLootItem("gold coin", 100, 1, "Rápido", isManualOrSim: true);
            RefreshHuntStats();
        };
        _quickLootBar.Controls.Add(btn100Gp);

        foreach (var itemName in suggestedItems.Take(7))
        {
            string captured = itemName;
            int price = _db.GetItemPrice(captured);
            var btn = new Button
            {
                Text = price > 0 ? $"+{captured} ({price:N0})" : $"+{captured}",
                AutoSize = true,
                Height = 24,
                Padding = new Padding(4, 0, 4, 0)
            };
            Theme.StyleButton(btn, Theme.BgCard);
            btn.Font = Theme.FontSmall;
            btn.Click += (_, _) =>
            {
                _engine.Session.RecordLootItem(captured, 1, _db.GetItemPrice(captured), "Rápido", isManualOrSim: true);
                RefreshHuntStats();
            };
            _quickLootBar.Controls.Add(btn);
        }

        _quickLootBar.ResumeLayout();
    }

    private void BuildWikiTab(TabPage page)
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterDistance = 350
        };

        // Top: Searchable Wiki (Creatures + Items with editable custom price)
        var topPanel = new Panel { Dock = DockStyle.Fill };
        var searchBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36 };
        searchBar.Controls.Add(new Label { Text = "Buscar (7.4):", AutoSize = true, Padding = new Padding(0, 7, 4, 0), ForeColor = Theme.Gold });
        _txtWikiSearch = new TextBox { Width = 280, BackColor = Theme.BgPanel, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle };
        _txtWikiSearch.TextChanged += (_, _) => RefreshWikiLists(_txtWikiSearch.Text);
        searchBar.Controls.Add(_txtWikiSearch);

        searchBar.Controls.Add(new Label { Text = "Preço customizado (GP):", AutoSize = true, Padding = new Padding(16, 7, 4, 0), ForeColor = Theme.TextMuted });
        _txtCustomPrice = new TextBox { Width = 90, BackColor = Theme.BgPanel, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle };
        var btnSavePrice = new Button { Text = "Salvar Preço", Size = new Size(100, 25) };
        Theme.StyleButton(btnSavePrice, Theme.Accent);
        btnSavePrice.Click += (_, _) =>
        {
            if (_lvItems.SelectedItems.Count == 0) return;
            string itemName = _lvItems.SelectedItems[0].Text;
            if (int.TryParse(_txtCustomPrice.Text.Trim(), out int gp) && gp >= 0)
            {
                _db.SetCustomPrice(itemName, gp);
                _engine.Session.RecalculateLootValue(_db.GetItemPrice);
                RefreshWikiLists(_txtWikiSearch.Text);
                RefreshHuntStats();
            }
        };
        searchBar.Controls.AddRange([_txtCustomPrice, btnSavePrice]);

        var wikiGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        wikiGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
        wikiGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));

        _lvCreatures = new ListView { Dock = DockStyle.Fill };
        Theme.StyleListView(_lvCreatures);
        _lvCreatures.Columns.Add("Criatura", 120);
        _lvCreatures.Columns.Add("HP", 52);
        _lvCreatures.Columns.Add("XP", 52);
        _lvCreatures.Columns.Add("Imunidades", 110);
        _lvCreatures.Columns.Add("Loots Notáveis", 200);

        _lvItems = new ListView { Dock = DockStyle.Fill };
        Theme.StyleListView(_lvItems);
        _lvItems.Columns.Add("Item", 145);
        _lvItems.Columns.Add("Valor GP", 75);
        _lvItems.Columns.Add("NPC / Buyer", 130);
        _lvItems.Columns.Add("Oz", 50);
        _lvItems.SelectedIndexChanged += (_, _) =>
        {
            if (_lvItems.SelectedItems.Count > 0)
                _txtCustomPrice.Text = _db.GetItemPrice(_lvItems.SelectedItems[0].Text).ToString();
        };

        wikiGrid.Controls.Add(_lvCreatures, 0, 0);
        wikiGrid.Controls.Add(_lvItems, 1, 0);

        topPanel.Controls.Add(wikiGrid);
        topPanel.Controls.Add(searchBar);
        split.Panel1.Controls.Add(topPanel);

        // Bottom: 7.4 Calculators (XP / ML / Skills)
        var calcPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 6, 0, 0) };
        for (int i = 0; i < 3; i++) calcPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));

        calcPanel.Controls.Add(BuildExpCalcCard(), 0, 0);
        calcPanel.Controls.Add(BuildMlCalcCard(), 1, 0);
        calcPanel.Controls.Add(BuildSkillCalcCard(), 2, 0);

        split.Panel2.Controls.Add(calcPanel);
        page.Controls.Add(split);
    }

    private Control BuildExpCalcCard()
    {
        var box = new GroupBox { Text = "Calculadora de Level (7.4)", ForeColor = Theme.Gold, Dock = DockStyle.Fill, Padding = new Padding(8) };
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        var numCurr = new NumericUpDown { Minimum = 1, Maximum = 400, Value = 40, Width = 80 };
        var numTarget = new NumericUpDown { Minimum = 2, Maximum = 400, Value = 50, Width = 80 };
        var lblOut = new Label { AutoSize = true, ForeColor = Theme.TextPrimary, Font = Theme.FontSmall, MaximumSize = new Size(270, 0) };

        void Recalc()
        {
            long diff = Math.Max(0, Tibia74Calculators.ExpForLevel((int)numTarget.Value) - Tibia74Calculators.ExpForLevel((int)numCurr.Value));
            double xph = _engine.Session.ExpPerHour;
            var etaTs = Tibia74Calculators.EstimateTimeToLevel(diff, xph);
            string eta = etaTs.HasValue ? $"\nTempo no XP/h atual: {(int)etaTs.Value.TotalHours}h {etaTs.Value.Minutes:00}m" : "";
            lblOut.Text = $"XP necessária: {diff:N0}\nPróximo lvl ({numCurr.Value + 1}): {Tibia74Calculators.ExpToNextLevel((int)numCurr.Value):N0}{eta}";
        }

        numCurr.ValueChanged += (_, _) => Recalc();
        numTarget.ValueChanged += (_, _) => Recalc();
        Recalc();

        layout.Controls.Add(MakeInlineRow("Level atual:", numCurr));
        layout.Controls.Add(MakeInlineRow("Level alvo:", numTarget));
        layout.Controls.Add(lblOut);
        box.Controls.Add(layout);
        return box;
    }

    private Control BuildMlCalcCard()
    {
        var box = new GroupBox { Text = "Calculadora de Magic Level (7.4)", ForeColor = Theme.Gold, Dock = DockStyle.Fill, Padding = new Padding(8) };
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        var cmbVoc = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        cmbVoc.Items.AddRange(["Sorcerer", "Druid", "Paladin", "Knight"]);
        cmbVoc.SelectedIndex = 0;

        var numCurr = new NumericUpDown { Minimum = 0, Maximum = 120, Value = 35, Width = 65 };
        var numTarget = new NumericUpDown { Minimum = 1, Maximum = 120, Value = 40, Width = 65 };
        var lblOut = new Label { AutoSize = true, ForeColor = Theme.TextPrimary, Font = Theme.FontSmall, MaximumSize = new Size(270, 0) };

        void Recalc()
        {
            var voc = Enum.Parse<Tibia74Calculators.Vocation>(cmbVoc.SelectedItem?.ToString() ?? "Sorcerer");
            long mana = Tibia74Calculators.ManaNeededForMagicLevel(voc, (int)numCurr.Value, (int)numTarget.Value);
            long mfs = (long)Math.Ceiling(mana / 45.0); // avg ~45 mana per MF in 7.4
            lblOut.Text = $"Mana necessária: {mana:N0}\n~{mfs:N0} Mana Fluids (~{mfs * 55:N0} gp)";
        }

        cmbVoc.SelectedIndexChanged += (_, _) => Recalc();
        numCurr.ValueChanged += (_, _) => Recalc();
        numTarget.ValueChanged += (_, _) => Recalc();
        Recalc();

        layout.Controls.Add(MakeInlineRow("Vocação:", cmbVoc));
        layout.Controls.Add(MakeInlineRow("ML atual / alvo:", numCurr, numTarget));
        layout.Controls.Add(lblOut);
        box.Controls.Add(layout);
        return box;
    }

    private Control BuildSkillCalcCard()
    {
        var box = new GroupBox { Text = "Calculadora de Skills (7.4)", ForeColor = Theme.Gold, Dock = DockStyle.Fill, Padding = new Padding(8) };
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        var cmbVoc = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        cmbVoc.Items.AddRange(["Knight", "Paladin", "Sorcerer", "Druid"]);
        cmbVoc.SelectedIndex = 0;

        var cmbSkill = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 85 };
        cmbSkill.Items.AddRange(["Melee", "Distance", "Shielding"]);
        cmbSkill.SelectedIndex = 0;

        var numCurr = new NumericUpDown { Minimum = 10, Maximum = 120, Value = 65, Width = 60 };
        var numTarget = new NumericUpDown { Minimum = 11, Maximum = 120, Value = 70, Width = 60 };
        var lblOut = new Label { AutoSize = true, ForeColor = Theme.TextPrimary, Font = Theme.FontSmall, MaximumSize = new Size(270, 0) };

        void Recalc()
        {
            var voc = Enum.Parse<Tibia74Calculators.Vocation>(cmbVoc.SelectedItem?.ToString() ?? "Knight");
            string skill = cmbSkill.SelectedItem?.ToString() ?? "Melee";
            var (hits, time) = Tibia74Calculators.SkillTrainingEstimate(voc, skill, (int)numCurr.Value, (int)numTarget.Value);
            lblOut.Text = $"Hits estimados: {hits:N0}\nTempo de treino: {(int)time.TotalHours}h {time.Minutes}m";
        }

        cmbVoc.SelectedIndexChanged += (_, _) => Recalc();
        cmbSkill.SelectedIndexChanged += (_, _) => Recalc();
        numCurr.ValueChanged += (_, _) => Recalc();
        numTarget.ValueChanged += (_, _) => Recalc();
        Recalc();

        layout.Controls.Add(MakeInlineRow("Voc / Skill:", cmbVoc, cmbSkill));
        layout.Controls.Add(MakeInlineRow("Atual / Alvo:", numCurr, numTarget));
        layout.Controls.Add(lblOut);
        box.Controls.Add(layout);
        return box;
    }

    private void BuildConfigTab(TabPage page)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

        // Left: Visual Calibration
        var grpCalib = new GroupBox { Text = "Calibração Visual (100% Passiva — Captura de Tela)", ForeColor = Theme.Gold, Dock = DockStyle.Fill, Padding = new Padding(12) };
        var calibFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };

        var lblOcrState = new Label
        {
            Text = _engine.OcrAvailable
                ? "OCR Nativo do Windows (Windows.Media.Ocr): ATIVO ✓"
                : "OCR Nativo do Windows indisponível — instale o pacote de idioma en-US no Windows.",
            ForeColor = _engine.OcrAvailable ? Theme.LootGreen : Theme.Danger,
            AutoSize = true,
            Padding = new Padding(0, 0, 0, 8)
        };

        var btnPickWindow = new Button { Text = "1. Selecionar Janela do Tibiantis", Size = new Size(290, 34) };
        Theme.StyleButton(btnPickWindow, Theme.Accent);
        btnPickWindow.Click += (_, _) => CalibrateWindow();
        _lblCalibWindow = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 2, 0, 10) };

        var btnCalibHp = new Button { Text = "2. Calibrar Barra de Vida (HP)", Size = new Size(290, 34) };
        Theme.StyleButton(btnCalibHp, Color.FromArgb(140, 42, 42));
        btnCalibHp.Click += (_, _) => CalibrateBar('r');
        _lblCalibHp = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 2, 0, 10) };

        var btnCalibMana = new Button { Text = "3. Calibrar Barra de Mana (MP)", Size = new Size(290, 34) };
        Theme.StyleButton(btnCalibMana, Color.FromArgb(35, 78, 150));
        btnCalibMana.Click += (_, _) => CalibrateBar('b');
        _lblCalibMana = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 2, 0, 10) };

        var btnCalibExp = new Button { Text = "4. Calibrar Experience (Janela Skills)", Size = new Size(290, 34) };
        Theme.StyleButton(btnCalibExp, Color.FromArgb(145, 110, 30));
        btnCalibExp.Click += (_, _) => CalibrateExpRegion();
        _lblCalibExp = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 2, 0, 10) };

        var btnCalibLog = new Button { Text = "5. Área do Default Chat (Dano / Avanços)", Size = new Size(300, 32) };
        Theme.StyleButton(btnCalibLog, Color.FromArgb(40, 110, 75));
        btnCalibLog.Click += (_, _) => CalibrateMessagesRegion();
        _lblCalibLog = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 2, 0, 8) };

        var btnCalibGoldBp = new Button { Text = "6. Calibrar Backpack de Gold (auto-GP)", Size = new Size(300, 32) };
        Theme.StyleButton(btnCalibGoldBp, Color.FromArgb(145, 112, 22));
        btnCalibGoldBp.Click += (_, _) => CalibrateGoldBackpack();
        _lblCalibGoldBp = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 2, 0, 8) };

        calibFlow.Controls.AddRange([lblOcrState, btnPickWindow, _lblCalibWindow, btnCalibHp, _lblCalibHp, btnCalibMana, _lblCalibMana, btnCalibExp, _lblCalibExp, btnCalibLog, _lblCalibLog, btnCalibGoldBp, _lblCalibGoldBp]);
        grpCalib.Controls.Add(calibFlow);

        // Right: Alerts, Popups & Overlay
        var grpAlerts = new GroupBox { Text = "Alertas, Popups & Overlay HUD", ForeColor = Theme.Gold, Dock = DockStyle.Fill, Padding = new Padding(12) };
        var alertFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        var cfg = _configService.Config;

        var chkSound = new CheckBox { Text = "Alertas sonoros ativados", Checked = cfg.SoundEnabled, AutoSize = true, ForeColor = Theme.TextPrimary };
        chkSound.CheckedChanged += (_, _) => { cfg.SoundEnabled = chkSound.Checked; _configService.Save(); };

        var chkLowHp = new CheckBox { Text = "Avisar Vida Baixa (%):", Checked = cfg.LowHpAlertEnabled, AutoSize = true, ForeColor = Theme.TextPrimary };
        var numLowHp = new NumericUpDown { Minimum = 5, Maximum = 95, Value = Math.Clamp(cfg.LowHpPercent, 5, 95), Width = 65 };
        chkLowHp.CheckedChanged += (_, _) => { cfg.LowHpAlertEnabled = chkLowHp.Checked; _configService.Save(); };
        numLowHp.ValueChanged += (_, _) => { cfg.LowHpPercent = (int)numLowHp.Value; _configService.Save(); };

        var chkMana = new CheckBox { Text = "Avisar Mana >= (pts):", Checked = cfg.ManaAlertEnabled, AutoSize = true, ForeColor = Theme.TextPrimary };
        var numMana = new NumericUpDown { Minimum = 10, Maximum = 5000, Value = Math.Clamp(cfg.ManaAlertPoints, 10, 5000), Width = 75 };
        chkMana.CheckedChanged += (_, _) => { cfg.ManaAlertEnabled = chkMana.Checked; _configService.Save(); };
        numMana.ValueChanged += (_, _) => { cfg.ManaAlertPoints = (int)numMana.Value; _configService.Save(); };

        var chkRarePopup = new CheckBox { Text = "Popup Rare Loot >= (GP):", Checked = cfg.RareLootPopupEnabled, AutoSize = true, ForeColor = Theme.TextPrimary };
        var numRareGp = new NumericUpDown { Minimum = 100, Maximum = 100000, Increment = 500, Value = Math.Clamp(cfg.RareLootMinValueGp, 100, 100000), Width = 85 };
        chkRarePopup.CheckedChanged += (_, _) => { cfg.RareLootPopupEnabled = chkRarePopup.Checked; _configService.Save(); };
        numRareGp.ValueChanged += (_, _) => { cfg.RareLootMinValueGp = (int)numRareGp.Value; _configService.Save(); };

        var chkAutoLook = new CheckBox { Text = "Detectar Look verde no centro da tela (automático)", Checked = cfg.AutoScanViewportLook, AutoSize = true, ForeColor = Theme.LootGreen };
        chkAutoLook.CheckedChanged += (_, _) => { cfg.AutoScanViewportLook = chkAutoLook.Checked; _configService.Save(); };

        var chkLookPrice = new CheckBox { Text = "Popup de preço NPC ao dar Look (You see...)", Checked = cfg.LookPricePopupEnabled, AutoSize = true, ForeColor = Theme.TextPrimary };
        chkLookPrice.CheckedChanged += (_, _) => { cfg.LookPricePopupEnabled = chkLookPrice.Checked; _configService.Save(); };

        _chkSettingsLookToLoot = new CheckBox { Text = "Somar item do Look automaticamente no Loot", Checked = cfg.AddLookedItemToLoot, AutoSize = true, ForeColor = Theme.TextPrimary };
        _chkSettingsLookToLoot.CheckedChanged += (_, _) =>
        {
            cfg.AddLookedItemToLoot = _chkSettingsLookToLoot.Checked;
            _configService.Save();
            if (_chkQuickLookToLoot is not null && _chkQuickLookToLoot.Checked != _chkSettingsLookToLoot.Checked)
                _chkQuickLookToLoot.Checked = _chkSettingsLookToLoot.Checked;
        };

        var chkLvlPopup = new CheckBox { Text = "Popup em Level Up / Skill Up", Checked = cfg.LevelUpPopupEnabled, AutoSize = true, ForeColor = Theme.TextPrimary };
        chkLvlPopup.CheckedChanged += (_, _) => { cfg.LevelUpPopupEnabled = chkLvlPopup.Checked; _configService.Save(); };

        var chkShotLvl = new CheckBox { Text = "Auto-Screenshot em Level Up / Skill Up", Checked = cfg.ScreenshotOnLevelUp, AutoSize = true, ForeColor = Theme.TextPrimary };
        chkShotLvl.CheckedChanged += (_, _) => { cfg.ScreenshotOnLevelUp = chkShotLvl.Checked; _configService.Save(); };

        var chkShotLoot = new CheckBox { Text = "Auto-Screenshot em Rare Loot", Checked = cfg.ScreenshotOnRareLoot, AutoSize = true, ForeColor = Theme.TextPrimary };
        chkShotLoot.CheckedChanged += (_, _) => { cfg.ScreenshotOnRareLoot = chkShotLoot.Checked; _configService.Save(); };

        var chkOverlayOnlyGame = new CheckBox { Text = "Mostrar Overlay apenas no Tibiantis (oculta no Alt+Tab)", Checked = cfg.OverlayOnlyWhenGameFocused, AutoSize = true, ForeColor = Theme.LootGreen };
        chkOverlayOnlyGame.CheckedChanged += (_, _) =>
        {
            cfg.OverlayOnlyWhenGameFocused = chkOverlayOnlyGame.Checked;
            _configService.Save();
            SyncOverlayVisibility();
        };

        var chkOverlayCompact = new CheckBox { Text = "Overlay Modo Compacto (ocultar listas de kills/loots)", Checked = cfg.OverlayCompactMode, AutoSize = true, ForeColor = Theme.TextPrimary };
        chkOverlayCompact.CheckedChanged += (_, _) =>
        {
            cfg.OverlayCompactMode = chkOverlayCompact.Checked;
            _configService.Save();
            _overlay.RefreshMode();
        };

        var chkClickThrough = new CheckBox { Text = "Overlay Click-Through (ignora cliques do mouse)", Checked = cfg.OverlayClickThrough, AutoSize = true, ForeColor = Theme.Gold };
        chkClickThrough.CheckedChanged += (_, _) =>
        {
            cfg.OverlayClickThrough = chkClickThrough.Checked;
            _configService.Save();
            _overlay.SetClickThrough(cfg.OverlayClickThrough);
        };

        var trkOpacity = new TrackBar
        {
            Minimum = 40,
            Maximum = 100,
            Value = Math.Clamp((int)Math.Round(cfg.OverlayOpacity * 100), 40, 100),
            Width = 220,
            TickFrequency = 10
        };
        trkOpacity.ValueChanged += (_, _) =>
        {
            cfg.OverlayOpacity = trkOpacity.Value / 100.0;
            _overlay.Opacity = cfg.OverlayOpacity;
        };
        trkOpacity.MouseUp += (_, _) => _configService.Save();
        trkOpacity.KeyUp += (_, _) => _configService.Save();

        alertFlow.Controls.AddRange([
            chkSound,
            MakeInlineRow("", chkLowHp, numLowHp),
            MakeInlineRow("", chkMana, numMana),
            MakeInlineRow("", chkRarePopup, numRareGp),
            chkAutoLook,
            chkLookPrice,
            _chkSettingsLookToLoot,
            chkLvlPopup,
            chkShotLvl,
            chkShotLoot,
            new Label { Text = " ", Height = 6 },
            chkOverlayOnlyGame,
            chkOverlayCompact,
            chkClickThrough,
            new Label { Text = "Opacidade do Overlay HUD:", AutoSize = true, ForeColor = Theme.TextMuted },
            trkOpacity
        ]);
        grpAlerts.Controls.Add(alertFlow);

        grid.Controls.Add(grpCalib, 0, 0);
        grid.Controls.Add(grpAlerts, 1, 0);
        page.Controls.Add(grid);
    }

    private T RunHiddenForCalibration<T>(Func<T> action)
    {
        _isCalibrating = true;
        bool overlayWasVisible = _overlay.Visible;
        if (overlayWasVisible) _overlay.Hide();
        Hide();
        Application.DoEvents();
        Thread.Sleep(60);

        try
        {
            return action();
        }
        finally
        {
            _isCalibrating = false;
            Show();
            Activate();
            SyncOverlayVisibility();
        }
    }

    private void CalibrateWindow()
    {
        IntPtr pickedHwnd = RunHiddenForCalibration(() =>
        {
            using var sel = new RegionSelectorForm(RegionSelectorForm.SelectionMode.Point,
                "Clique em qualquer lugar DENTRO da janela do Tibiantis (ESC cancela)");
            if (sel.ShowDialog() != DialogResult.OK || !sel.SelectedPoint.HasValue)
                return IntPtr.Zero;

            var pt = sel.SelectedPoint.Value;
            sel.Hide();
            Application.DoEvents();
            return TibiaWindow.GetWindowAtScreenPoint(pt.X, pt.Y);
        });

        if (pickedHwnd == IntPtr.Zero) return;

        bool isSelf = pickedHwnd == Handle || (_overlay.IsHandleCreated && pickedHwnd == _overlay.Handle);
        if (isSelf)
        {
            MessageBox.Show("Clique diretamente sobre a janela do Tibiantis.", "Calibração", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var (title, cls) = TibiaWindow.GetWindowInfo(pickedHwnd);
        _engine.AttachWindow(pickedHwnd, title, cls, "window");
        RefreshCalibrationLabels();
    }

    private void CalibrateBar(char channel)
    {
        string name = channel == 'r' ? "VIDA (vermelha)" : "MANA (azul)";
        Point? picked = RunHiddenForCalibration(() =>
        {
            using var sel = new RegionSelectorForm(RegionSelectorForm.SelectionMode.Point,
                $"Clique na parte CHEIA da barra de {name} no Tibiantis (ESC cancela)");
            return sel.ShowDialog() == DialogResult.OK ? sel.SelectedPoint : null;
        });
        if (!picked.HasValue) return;

        var clientPt = _engine.ScreenToClient(picked.Value);
        var frame = _engine.CaptureCurrentFrame();
        if (!clientPt.HasValue || frame is null)
        {
            MessageBox.Show("Selecione primeiro a janela do Tibiantis (passo 1) e deixe ela aberta (não minimizada).", "Calibração", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var bar = BarReader.FindBar(frame, clientPt.Value.X, clientPt.Value.Y, channel);
        if (bar is null)
        {
            MessageBox.Show($"Não encontrei a barra de {name} nesse ponto. Clique bem em cima da parte colorida (cheia) da barra.", "Calibração", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (channel == 'r') _configService.Config.HpBar = bar;
        else _configService.Config.ManaBar = bar;
        _configService.Save();
        RefreshCalibrationLabels();
    }

    private void CalibrateExpRegion()
    {
        Rectangle? picked = RunHiddenForCalibration(() =>
        {
            using var sel = new RegionSelectorForm(RegionSelectorForm.SelectionMode.Rectangle,
                "Arraste um retângulo em volta do NÚMERO de Experience na janela Skills (ESC cancela)");
            return sel.ShowDialog() == DialogResult.OK ? sel.SelectedRectangle : null;
        });
        if (!picked.HasValue) return;

        var rect = picked.Value;
        var tl = _engine.ScreenToClient(new Point(rect.Left, rect.Top));
        var br = _engine.ScreenToClient(new Point(rect.Right, rect.Bottom));
        if (!tl.HasValue || !br.HasValue)
        {
            MessageBox.Show("Selecione primeiro a janela do Tibiantis (passo 1).", "Calibração", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var region = new RectConfig
        {
            X = Math.Min(tl.Value.X, br.Value.X),
            Y = Math.Min(tl.Value.Y, br.Value.Y),
            Width = Math.Abs(br.Value.X - tl.Value.X),
            Height = Math.Abs(br.Value.Y - tl.Value.Y)
        };

        var frame = _engine.CaptureCurrentFrame();
        long? testRead = BarReader.ReadNumberInRegion(frame, region);
        _configService.Config.ExpNumberRegion = region;
        _configService.Save();
        _engine.ResetExpBaseline();
        RefreshCalibrationLabels();

        if (testRead.HasValue)
            MessageBox.Show($"Experience lida com sucesso: {testRead.Value:N0}", "Calibração Skills", MessageBoxButtons.OK, MessageBoxIcon.Information);
        else
            MessageBox.Show("Área salva, mas não li um número agora. Confira se a janela Skills está aberta e o retângulo cobre só o número da Experience.", "Calibração Skills", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void CalibrateMessagesRegion()
    {
        Rectangle? picked = RunHiddenForCalibration(() =>
        {
            using var sel = new RegionSelectorForm(RegionSelectorForm.SelectionMode.Rectangle,
                "Arraste sobre o Default Chat ou área de mensagens verdes/brancas na tela (ESC cancela)");
            return sel.ShowDialog() == DialogResult.OK ? sel.SelectedRectangle : null;
        });
        if (!picked.HasValue) return;

        var rect = picked.Value;
        var tl = _engine.ScreenToClient(new Point(rect.Left, rect.Top));
        var br = _engine.ScreenToClient(new Point(rect.Right, rect.Bottom));
        if (!tl.HasValue || !br.HasValue)
        {
            MessageBox.Show("Selecione primeiro a janela do Tibiantis (passo 1).", "Calibração", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _configService.Config.GameMessagesRegion = new RectConfig
        {
            X = Math.Min(tl.Value.X, br.Value.X),
            Y = Math.Min(tl.Value.Y, br.Value.Y),
            Width = Math.Abs(br.Value.X - tl.Value.X),
            Height = Math.Abs(br.Value.Y - tl.Value.Y)
        };
        _configService.Save();
        RefreshCalibrationLabels();
    }

    private void CalibrateGoldBackpack()
    {
        Rectangle? picked = RunHiddenForCalibration(() =>
        {
            using var sel = new RegionSelectorForm(RegionSelectorForm.SelectionMode.Rectangle,
                "Arraste um retângulo sobre os slots da sua Backpack de Gold aberta (ESC cancela)");
            return sel.ShowDialog() == DialogResult.OK ? sel.SelectedRectangle : null;
        });
        if (!picked.HasValue) return;

        var rect = picked.Value;
        var tl = _engine.ScreenToClient(new Point(rect.Left, rect.Top));
        var br = _engine.ScreenToClient(new Point(rect.Right, rect.Bottom));
        if (!tl.HasValue || !br.HasValue)
        {
            MessageBox.Show("Selecione primeiro a janela do Tibiantis (passo 1).", "Calibração", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var region = new RectConfig
        {
            X = Math.Min(tl.Value.X, br.Value.X),
            Y = Math.Min(tl.Value.Y, br.Value.Y),
            Width = Math.Abs(br.Value.X - tl.Value.X),
            Height = Math.Abs(br.Value.Y - tl.Value.Y)
        };

        var frame = _engine.CaptureCurrentFrame();
        var testRes = BackpackGoldReader.ScanGold(frame, region);
        _configService.Config.GoldBackpackRegion = region;
        _configService.Save();
        _engine.ResetGoldBaseline();
        RefreshCalibrationLabels();

        if (testRes is not null)
        {
            string details = testRes.PlatinumCoins > 0
                ? $"{testRes.TotalGp:N0} gp ({testRes.GoldCoins:N0} gold em {testRes.GoldSlotsFound} slot(s) + {testRes.PlatinumCoins:N0} platinum em {testRes.PlatinumSlotsFound} slot(s))"
                : $"{testRes.TotalGp:N0} gp em {testRes.GoldSlotsFound} slot(s) de ouro";
            MessageBox.Show(
                $"Backpack de Gold calibrada!\nSlots de container detectados: {testRes.ContainerSlotsDetected}\nDetectado agora: {details}.\nTodo ouro novo que entrar nesses slots será somado automaticamente.",
                "Calibração Gold BP", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else
        {
            MessageBox.Show(
                "Área salva, mas não detectei slots da Backpack nem moedas agora. Confira se a Backpack está aberta dentro do retângulo selecionado.",
                "Calibração Gold BP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void CalibrateSkillBar(string slot, string displayName)
    {
        Point? picked = RunHiddenForCalibration(() =>
        {
            using var sel = new RegionSelectorForm(RegionSelectorForm.SelectionMode.Point,
                $"Clique em cima da barra de progresso de {displayName} na janela Skills (ESC cancela)");
            return sel.ShowDialog() == DialogResult.OK ? sel.SelectedPoint : null;
        });
        if (!picked.HasValue) return;

        var clientPt = _engine.ScreenToClient(picked.Value);
        var frame = _engine.CaptureCurrentFrame();
        if (!clientPt.HasValue || frame is null)
        {
            MessageBox.Show("Selecione primeiro a janela do Tibiantis (aba Calibração & Alertas, passo 1).", "Calibração Treino", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var found = BarReader.FindSkillBar(frame, clientPt.Value.X, clientPt.Value.Y);
        if (!found.HasValue)
        {
            MessageBox.Show($"Não encontrei a barra de {displayName} nesse ponto. Deixe a janela Skills aberta e clique bem em cima da barra de progresso.", "Calibração Treino", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var (bar, lvl) = found.Value;
        double? pct = BarReader.MeasurePercent(frame, bar);

        if (slot == "primary") _configService.Config.PrimarySkillBar = bar;
        else if (slot == "shielding") _configService.Config.ShieldingSkillBar = bar;
        else _configService.Config.MagicSkillBar = bar;

        _configService.Save();
        _engine.Training.ResetBaselines();
        RefreshCalibrationLabels();
        RefreshHuntStats();

        string lvlTxt = lvl.HasValue ? $"Nível {lvl.Value}" : "nível não lido";
        string pctTxt = pct.HasValue ? $"{pct.Value:0.#}% (falta {Math.Max(0, 100 - pct.Value):0.#}%)" : "--";
        MessageBox.Show($"{displayName} calibrada!\nDetectado: {lvlTxt} — {pctTxt}", "Calibração Treino", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void CalibrateBattleList()
    {
        Rectangle? picked = RunHiddenForCalibration(() =>
        {
            using var sel = new RegionSelectorForm(RegionSelectorForm.SelectionMode.Rectangle,
                "Arraste um retângulo sobre a área da Battle List (ESC cancela)");
            return sel.ShowDialog() == DialogResult.OK ? sel.SelectedRectangle : null;
        });
        if (!picked.HasValue) return;

        var rect = picked.Value;
        var tl = _engine.ScreenToClient(new Point(rect.Left, rect.Top));
        var br = _engine.ScreenToClient(new Point(rect.Right, rect.Bottom));
        if (!tl.HasValue || !br.HasValue)
        {
            MessageBox.Show("Selecione primeiro a janela do Tibiantis (passo 1).", "Calibração Treino", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var region = new RectConfig
        {
            X = Math.Min(tl.Value.X, br.Value.X),
            Y = Math.Min(tl.Value.Y, br.Value.Y),
            Width = Math.Abs(br.Value.X - tl.Value.X),
            Height = Math.Abs(br.Value.Y - tl.Value.Y)
        };

        var frame = _engine.CaptureCurrentFrame();
        bool hasTarget = BarReader.HasBattleTarget(frame, region);
        _configService.Config.BattleListRegion = region;
        _configService.Save();
        RefreshCalibrationLabels();

        MessageBox.Show(
            hasTarget
                ? "Battle List calibrada! Alvo vermelho detectado agora ✓"
                : "Battle List calibrada! Nenhum alvo atacado no momento (assim que atacar um bicho ele vai marcar ALVO: OK).",
            "Calibração Battle List", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void SafeUiInvoke(Action action)
    {
        if (IsDisposed || Disposing || !IsHandleCreated)
            return;

        try
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed && !Disposing)
                    action();
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void WireEngineEvents()
    {
        _engine.VitalsUpdated += snap => SafeUiInvoke(() =>
        {
            SyncOverlayVisibility();
            _overlay.UpdateVitals(snap);
            if (!snap.WindowFound)
                _lblVitalsStatus.Text = "Janela do Tibiantis não encontrada";
            else if (snap.WindowMinimized)
                _lblVitalsStatus.Text = "Tibiantis minimizado (captura pausada)";
            else
            {
                string hp = snap.HpNumber.HasValue ? $"{snap.HpNumber}" : snap.HpPercent.HasValue ? $"{Math.Round(snap.HpPercent.Value)}%" : "--";
                string mp = snap.ManaNumber.HasValue ? $"{snap.ManaNumber}" : snap.ManaPercent.HasValue ? $"{Math.Round(snap.ManaPercent.Value)}%" : "--";
                string exp = snap.CurrentExp.HasValue ? $"   |   XP: {snap.CurrentExp.Value:N0}" : "";
                int? bpGp = _engine.CurrentBackpackGoldGp;
                string bp = bpGp.HasValue ? $"   |   BP: {bpGp.Value:N0} gp" : "";
                _lblVitalsStatus.Text = $"Conectado ✓   HP: {hp}   |   MP: {mp}{exp}{bp}";
            }
        });

        _engine.SessionUpdated += () => SafeUiInvoke(RefreshHuntStats);

        _engine.RareLootDetected += rare => SafeUiInvoke(() => PopupNotificationForm.ShowPopup(
            "Rare Loot!",
            rare.Quantity > 1 ? $"{rare.Quantity}x {rare.ItemName}" : rare.ItemName,
            $"Drop de {rare.Creature} • Valor estimado: {rare.TotalValueGp:N0} gp",
            Theme.Gold));

        _engine.ItemLookedUp += look => SafeUiInvoke(() =>
        {
            long total = (long)look.Quantity * look.UnitPriceGp;
            string title = look.Quantity > 1 ? $"{look.Quantity}x {look.ItemName}" : look.ItemName;
            string lootTag = look.AddedToLoot ? " [+Loot]" : "";
            PopupNotificationForm.ShowPopup(
                $"Price Check (7.4){lootTag}",
                $"{title} — {total:N0} gp",
                $"NPC: {look.NpcBuyer} • {look.WeightOz:0.#} oz",
                total >= _configService.Config.RareLootMinValueGp ? Theme.Gold : Theme.Accent,
                5000);
        });

        _engine.AdvancementDetected += adv => SafeUiInvoke(() => PopupNotificationForm.ShowPopup(
            adv.Kind,
            adv.Summary,
            "Parabéns! (Screenshot automática se ativada)",
            Theme.LootGreen, 6500));

        _engine.TimerAlertTriggered += alert => SafeUiInvoke(() => PopupNotificationForm.ShowPopup(
            alert.IsExpired ? "Timer Expirado!" : "Timer Acabando!",
            alert.Label,
            alert.IsExpired
                ? "Acabou agora — hora de renovar no Tibiantis!"
                : $"Restam {(int)Math.Ceiling(alert.Remaining.TotalSeconds)}s para acabar",
            alert.IsExpired ? Theme.HpRed : Theme.Gold,
            4500));
    }

    private void RefreshHuntStats()
    {
        var snap = _engine.Session.GetSnapshot();
        var trainSnap = _engine.Training.GetSnapshot(_configService.Config);
        var activeTimers = _engine.Timers.GetActiveSnapshots(_configService.Config.TimerWarnSeconds);

        _btnStartPause.Text = snap.IsRunning ? "⏸ Pausar Hunt" : snap.IsPausedByUser ? "▶ Retomar Hunt" : "▶ Iniciar Hunt";
        _lblTimer.Text = $"{(int)snap.Elapsed.TotalHours:00}:{snap.Elapsed.Minutes:00}:{snap.Elapsed.Seconds:00}";
        _lblExpHour.Text = $"{Math.Round(snap.ExpPerHour):N0} XP/h";
        _overlay.UpdateSession(snap, trainSnap, activeTimers);

        RefreshTrainingUi(trainSnap);
        RefreshTimersUi(activeTimers);

        // Only rebuild Hunt tables & log feed when session data actually changed
        if (snap.Version == _lastRenderedSessionVersion)
            return;
        _lastRenderedSessionVersion = snap.Version;

        _lblTotalExp.Text = $"{snap.TotalExp:N0}";
        _lblKills.Text = $"{snap.TotalKills:N0}";
        _lblLootGp.Text = $"{snap.TotalLootGp:N0} gp";
        _lblSuppliesGp.Text = $"{snap.TotalSuppliesGp:N0} gp";
        _lblBalanceGp.Text = $"{(snap.BalanceGp >= 0 ? "+" : "")}{snap.BalanceGp:N0} gp";
        _lblBalanceGp.ForeColor = snap.BalanceGp >= 0 ? Theme.LootGreen : Theme.Danger;
        _lblDamage.Text = $"{snap.TotalDamageTaken:N0} HP";

        // Update Loot list
        _lvLoot.BeginUpdate();
        _lvLoot.Items.Clear();
        foreach (var kv in snap.LootedItems.OrderByDescending(k => (long)k.Value * _db.GetItemPrice(k.Key)))
        {
            int unit = _db.GetItemPrice(kv.Key);
            var lvi = new ListViewItem(kv.Key);
            lvi.SubItems.Add(kv.Value.ToString("N0"));
            lvi.SubItems.Add(unit.ToString("N0"));
            lvi.SubItems.Add(((long)kv.Value * unit).ToString("N0"));
            if (_db.IsRareItem(kv.Key, _configService.Config.RareLootMinValueGp))
                lvi.ForeColor = Theme.Gold;
            _lvLoot.Items.Add(lvi);
        }
        _lvLoot.EndUpdate();

        // Update Kills list
        _lvKills.BeginUpdate();
        _lvKills.Items.Clear();
        foreach (var kv in snap.KillsByCreature.OrderByDescending(k => k.Value))
        {
            var lvi = new ListViewItem(kv.Key);
            lvi.SubItems.Add(kv.Value.ToString("N0"));
            _lvKills.Items.Add(lvi);
        }
        _lvKills.EndUpdate();

        RebuildQuickLootBar(snap.KillsByCreature);

        // Update Recent logs
        _lbRecentLogs.BeginUpdate();
        _lbRecentLogs.Items.Clear();
        foreach (var entry in snap.RecentLogs)
            _lbRecentLogs.Items.Add($"[{entry.Timestamp:HH:mm:ss}] {entry.Text}");
        _lbRecentLogs.EndUpdate();
    }

    private void RefreshTimersUi(IReadOnlyList<ActiveTimerSnapshot> activeTimers)
    {
        var byId = activeTimers.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, lbl) in _timerStatusLabels)
        {
            if (byId.TryGetValue(id, out var t))
            {
                if (t.IsExpired)
                {
                    lbl.Text = "RENOVAR!";
                    lbl.ForeColor = Theme.Danger;
                }
                else
                {
                    lbl.Text = $"{(int)t.Remaining.TotalMinutes:00}:{t.Remaining.Seconds:00}";
                    lbl.ForeColor = t.IsWarning ? Theme.Gold : Theme.LootGreen;
                }
            }
            else
            {
                lbl.Text = "Inativo";
                lbl.ForeColor = Theme.TextMuted;
            }
        }
    }

    private void RefreshTrainingUi(TrainingSnapshot t)
    {
        _btnTrainStartPause.Text = t.IsRunning ? "⏸ Pausar Treino" : t.IsPausedByUser ? "▶ Retomar Treino" : "▶ Iniciar Treino";
        _lblTrainTimer.Text = $"{(int)t.Elapsed.TotalHours:00}:{t.Elapsed.Minutes:00}:{t.Elapsed.Seconds:00}";

        _lblTrainPrimary.Text = FormatSkillCard(t.PrimarySkill);
        _lblTrainShield.Text = FormatSkillCard(t.ShieldingSkill);
        _lblTrainMagic.Text = FormatSkillCard(t.MagicSkill);

        string primPace = t.PrimarySkill.MeasuredPercentPerHour.HasValue
            ? $"Atk: {t.PrimarySkill.MeasuredPercentPerHour.Value:0.#}%/h (+{t.PrimarySkill.SessionGainPercent:0.#}%)"
            : $"Atk ganho: +{t.PrimarySkill.SessionGainPercent:0.#}%";
        string shldPace = t.ShieldingSkill.MeasuredPercentPerHour.HasValue
            ? $"Shld: {t.ShieldingSkill.MeasuredPercentPerHour.Value:0.#}%/h (+{t.ShieldingSkill.SessionGainPercent:0.#}%)"
            : $"Shld ganho: +{t.ShieldingSkill.SessionGainPercent:0.#}%";
        _lblTrainPace.Text = $"{primPace}\n{shldPace}";

        if (!t.BattleListCalibrated)
        {
            _lblTrainTarget.Text = "Não calibrado";
            _lblTrainTarget.ForeColor = Theme.TextMuted;
        }
        else if (t.HasTarget)
        {
            _lblTrainTarget.Text = "ATACANDO ✓";
            _lblTrainTarget.ForeColor = Theme.LootGreen;
        }
        else
        {
            _lblTrainTarget.Text = "SEM ALVO!";
            _lblTrainTarget.ForeColor = Theme.Danger;
        }

        _lblTrainFood.Text = t.NeedsFood ? "COMER AGORA!" : "Regen OK ✓";
        _lblTrainFood.ForeColor = t.NeedsFood ? Theme.Gold : Theme.LootGreen;

        string idleStr = $"{(int)t.IdleDuration.TotalMinutes:00}:{t.IdleDuration.Seconds:00}";
        _lblTrainIdle.Text = t.IsIdleAlert ? $"VIRAR! {idleStr}" : idleStr;
        _lblTrainIdle.ForeColor = t.IsIdleAlert ? Theme.Danger : Theme.TextPrimary;
    }

    private static string FormatSkillCard(SkillProgressSnapshot sk)
    {
        if (!sk.IsCalibrated && !sk.CurrentPercent.HasValue)
            return "Não calibrado";
        string lvl = sk.CurrentLevel.HasValue ? $"Lvl {sk.CurrentLevel.Value}" : "Lvl --";
        string pct = sk.CurrentPercent.HasValue
            ? $"{sk.CurrentPercent.Value:0.#}% (falta {Math.Max(0, 100 - sk.CurrentPercent.Value):0.#}%)"
            : "Abra Skills";
        string eta = sk.EstimatedTimeToNext.HasValue
            ? $"ETA {(sk.EtaIsMeasured ? "" : "~")}{(int)sk.EstimatedTimeToNext.Value.TotalHours}h {sk.EstimatedTimeToNext.Value.Minutes:00}m"
            : "ETA --";
        return $"{lvl} • {pct}\n{eta}";
    }

    private void RefreshWikiLists(string query)
    {
        _lvCreatures.BeginUpdate();
        _lvCreatures.Items.Clear();
        foreach (var c in _db.SearchCreatures(query))
        {
            var lvi = new ListViewItem(c.Name);
            lvi.SubItems.Add(c.Hp.ToString("N0"));
            lvi.SubItems.Add(c.Exp.ToString("N0"));
            lvi.SubItems.Add(c.Immunities);
            lvi.SubItems.Add(string.Join(", ", c.NotableLoot));
            _lvCreatures.Items.Add(lvi);
        }
        _lvCreatures.EndUpdate();

        _lvItems.BeginUpdate();
        _lvItems.Items.Clear();
        foreach (var i in _db.SearchItems(query))
        {
            int price = _db.GetItemPrice(i.Name);
            var lvi = new ListViewItem(i.Name);
            lvi.SubItems.Add(price.ToString("N0"));
            lvi.SubItems.Add(i.NpcBuyer);
            lvi.SubItems.Add(i.WeightOz.ToString("0.#"));
            if (i.IsRare) lvi.ForeColor = Theme.Gold;
            _lvItems.Items.Add(lvi);
        }
        _lvItems.EndUpdate();
    }

    private void RefreshCalibrationLabels()
    {
        var cfg = _configService.Config;
        _lblCalibWindow.Text = cfg.TargetWindow is null
            ? "Não configurado"
            : $"Janela: \"{cfg.TargetWindow.Title}\" ({cfg.TargetWindow.ClassName})";
        _lblCalibHp.Text = cfg.HpBar is null
            ? "Não calibrada"
            : $"HP: X={cfg.HpBar.X0}..{cfg.HpBar.X1}, Y={cfg.HpBar.Y}";
        _lblCalibMana.Text = cfg.ManaBar is null
            ? "Não calibrada"
            : $"Mana: X={cfg.ManaBar.X0}..{cfg.ManaBar.X1}, Y={cfg.ManaBar.Y}";
        _lblCalibExp.Text = cfg.ExpNumberRegion is not { IsValid: true }
            ? "Não calibrada (recomendado para XP/h exato!)"
            : $"Skills Experience: ({cfg.ExpNumberRegion.X}, {cfg.ExpNumberRegion.Y}) {cfg.ExpNumberRegion.Width}x{cfg.ExpNumberRegion.Height}px";
        _lblCalibLog.Text = cfg.GameMessagesRegion is not { IsValid: true }
            ? "Não calibrada (opcional: Dano / Avanços no Default Chat)"
            : $"Default Chat: ({cfg.GameMessagesRegion.X}, {cfg.GameMessagesRegion.Y}) {cfg.GameMessagesRegion.Width}x{cfg.GameMessagesRegion.Height}px";
        _lblCalibGoldBp.Text = cfg.GoldBackpackRegion is not { IsValid: true }
            ? "Não calibrada (opcional: conta GPs automaticamente na Backpack!)"
            : $"Gold BP: ({cfg.GoldBackpackRegion.X}, {cfg.GoldBackpackRegion.Y}) {cfg.GoldBackpackRegion.Width}x{cfg.GoldBackpackRegion.Height}px";

        _lblCalibPrimSkill.Text = cfg.PrimarySkillBar is null
            ? "Não calibrada"
            : $"Ataque: X={cfg.PrimarySkillBar.X0}..{cfg.PrimarySkillBar.X1}, Y={cfg.PrimarySkillBar.Y} (ch={cfg.PrimarySkillBar.Channel})";
        _lblCalibShieldSkill.Text = cfg.ShieldingSkillBar is null
            ? "Não calibrada"
            : $"Shielding: X={cfg.ShieldingSkillBar.X0}..{cfg.ShieldingSkillBar.X1}, Y={cfg.ShieldingSkillBar.Y} (ch={cfg.ShieldingSkillBar.Channel})";
        _lblCalibMagicSkill.Text = cfg.MagicSkillBar is null
            ? "Não calibrada"
            : $"Magic Level: X={cfg.MagicSkillBar.X0}..{cfg.MagicSkillBar.X1}, Y={cfg.MagicSkillBar.Y} (ch={cfg.MagicSkillBar.Channel})";
        _lblCalibBattleList.Text = cfg.BattleListRegion is not { IsValid: true }
            ? "Não calibrada"
            : $"Battle List: ({cfg.BattleListRegion.X}, {cfg.BattleListRegion.Y}) {cfg.BattleListRegion.Width}x{cfg.BattleListRegion.Height}px";
    }

    private static Panel MakeStatCard(string title, out Label valueLabel, string initial, Color valueColor)
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.BgCard,
            Margin = new Padding(4),
            Padding = new Padding(10, 6, 10, 6)
        };
        var lblTitle = new Label
        {
            Text = title,
            Font = Theme.FontSmall,
            ForeColor = Theme.TextMuted,
            Dock = DockStyle.Top,
            Height = 18
        };
        valueLabel = new Label
        {
            Text = initial,
            Font = Theme.FontStatValue,
            ForeColor = valueColor,
            Dock = DockStyle.Fill
        };
        panel.Controls.Add(valueLabel);
        panel.Controls.Add(lblTitle);
        return panel;
    }

    private static FlowLayoutPanel MakeInlineRow(string label, params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
        if (!string.IsNullOrEmpty(label))
            row.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = Theme.TextMuted, Padding = new Padding(0, 5, 4, 0) });
        row.Controls.AddRange(controls);
        return row;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _uiTimer.Stop();
        _uiTimer.Dispose();
        _engine.Stop();
        PopupNotificationForm.CloseAll();
        _overlay.CloseForShutdown();
        base.OnFormClosing(e);
    }
}
