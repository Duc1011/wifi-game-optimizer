using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WiFiGameOptimizer;

enum StatusTone { Neutral, Success, Error }

sealed class MainForm : Form
{
    readonly StateStore store;
    readonly OptimizerOrchestrator orchestrator;
    readonly bool smoke;
    readonly CancellationTokenSource shutdown = new();

    OptimizerSettings settings;
    WifiAdapter? currentWifi;
    WifiRadioStatus? currentRadio;
    NicRecommendation[] currentNicRecs = Array.Empty<NicRecommendation>();
    readonly GearUpMonitor gearUpMonitor = new(new WindowsGearUpProbe());
    System.Windows.Forms.Timer? monitorTimer;
    NotificationService? notifier;
    GearUpStatus? latestGearUp;
    bool busy, closing, forceExit, trayTipShown, polling, userDisabledDuringBoost, lastOptHasError;
    int wifiDropStreak;
    bool wifiDropAlerted;
    NotifyIcon? trayIcon;
    ToolStripMenuItem? trayToggleItem;
    ToolStripMenuItem? trayNotifyItem;

    readonly Label adminBadge = Theme.Label("", 9, true, Theme.Green);
    readonly Button elevateBtn = Theme.Button("Nâng quyền");
    readonly Label wifiLine = Theme.Label("Đang kiểm tra Wi-Fi…", 10, true, Theme.Ink);
    readonly Button refreshBtn = Theme.Button("↻");
    readonly Panel dfsBar = new() { Dock = DockStyle.Top, Height = 30, BackColor = Theme.Panel, Visible = false };
    readonly Label dfsHint = Theme.Label("Đang ở kênh DFS — dễ giật khi gặp radar", 9, false, Theme.Amber);
    readonly Button dfsChannelBtn = Theme.Button("Gợi ý kênh");
    readonly Panel gearUpBar = new() { Dock = DockStyle.Top, Height = 28, BackColor = Theme.Panel, Padding = new(0, 4, 0, 0) };
    readonly Label gearUpLine = Theme.Label("● GearUP: Đang kiểm tra…", 9, false, Theme.Muted);
    readonly Button notifyConfigBtn = Theme.Button("Thông báo: Bật");

    readonly Button heroBtn = Theme.Button("BẬT TỐI ƯU WI-FI CHO GAME", true);

    readonly CheckBox chkGameMode = MakeCheck();
    readonly Label lblGameMode = MakeCheckTitle("Wi-Fi Game Mode");
    readonly Label badgeGameMode = Theme.Label("Đang tắt", 9, true, Theme.Muted);
    readonly Label subGameMode = Theme.Label("Tắt quét nền · Media Streaming · Power Max Perf", 8.5f, false, Theme.Muted);

    readonly CheckBox chkDriver = MakeCheck();
    readonly Label lblDriver = MakeCheckTitle("Tối ưu Driver Wi-Fi");
    readonly Label badgeDriver = Theme.Label("—", 9, true, Theme.Muted);
    readonly Label subDriver = Theme.Label("Đang đọc thông số card Wi-Fi…", 8.5f, false, Theme.Muted);
    readonly Button driverDetailBtn = Theme.Button("Chi tiết");

    readonly CheckBox chkDscp = MakeCheck();
    readonly Label lblDscp = MakeCheckTitle("Ưu tiên gói Game (WMM/DSCP)");
    readonly Label badgeDscp = Theme.Label("Chưa bật", 9, true, Theme.Muted);
    readonly TextBox exeBox = Theme.Text("wwm.exe", 150);
    readonly Button browseExeBtn = Theme.Button("Chọn .exe");
    readonly ComboBox dscpCombo = new()
    {
        Width = 104, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Side,
        ForeColor = Theme.Ink, Font = Theme.Font(9), FlatStyle = FlatStyle.Flat, Margin = new(0, 2, 0, 2)
    };

    readonly CheckBox chkBgThrottle = MakeCheck();
    readonly Label lblBgThrottle = MakeCheckTitle("Giới hạn tải nền");
    readonly Label badgeBgThrottle = Theme.Label("Tắt", 9, true, Theme.Muted);
    readonly Label subBgThrottle = Theme.Label("", 8.5f, false, Theme.Muted);
    readonly Button editBgBtn = Theme.Button("Sửa");

    readonly Button channelGuideBtn = Theme.Button("Gợi ý kênh Router");
    readonly Button restoreAllBtn = Theme.Button("Khôi phục tất cả mặc định");
    readonly Label statusLabel = Theme.Label("Sẵn sàng. Bấm nút lớn ở trên để tối ưu ngay.", 9, false, Theme.Muted);

    public int SmokeExitCode { get; private set; }
    public int LastIdentityHr { get; private set; } = -1;

    public MainForm(StateStore store, bool smoke)
    {
        this.store = store;
        this.smoke = smoke;
        settings = store.LoadSettings();
        orchestrator = new(store, new WindowsWifiRuntimeBackend(), new WindowsNicPropertyBackend(),
            new WindowsGameQosBackend(), new WindowsBgThrottleBackend());

        Text = "Wi-Fi Game Optimizer";
        BackColor = Theme.Base;
        ForeColor = Theme.Ink;
        Font = Theme.Font(9.5f);
        Size = new Size(560, 708);
        MinimumSize = new Size(520, 668);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = new Padding(18, 16, 18, 14);
        Icon = LoadAppIcon();

        BuildLayout();
        BuildTray();
        WireEvents();
        SystemEvents.SessionEnding += OnSessionEnding;

        Shown += async (_, _) => await OnStartup();
    }

    static CheckBox MakeCheck() => new()
    {
        Text = "", AutoSize = false, Size = new Size(18, 20), Cursor = Cursors.Hand, Margin = new(0, 3, 6, 0)
    };

    static Label MakeCheckTitle(string text) => new()
    {
        Text = text, AutoSize = true, Font = Theme.Font(10, true), ForeColor = Theme.Ink,
        UseMnemonic = false, Cursor = Cursors.Hand, Margin = new(0, 1, 8, 2)
    };

    void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Theme.Base
        };
        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.AutoSize)); // Header
        root.RowStyles.Add(new(SizeType.AutoSize)); // Wi-Fi info card
        root.RowStyles.Add(new(SizeType.Absolute, 66)); // Hero button
        root.RowStyles.Add(new(SizeType.Percent, 100)); // 4 cards
        root.RowStyles.Add(new(SizeType.AutoSize)); // Footer buttons
        root.RowStyles.Add(new(SizeType.Absolute, 42)); // Status line

        // 1. Header
        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Margin = new(0, 0, 0, 10) };
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        var title = Theme.Label("Wi-Fi Game Optimizer", 15.5f, true, Theme.Ink);
        title.Margin = new(0);
        adminBadge.Margin = new(8, 8, 8, 0);
        elevateBtn.Height = 28;
        elevateBtn.MinimumSize = new(0, 28);
        elevateBtn.Margin = new(0, 3, 0, 0);
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(adminBadge, 1, 0);
        header.Controls.Add(elevateBtn, 2, 0);
        root.Controls.Add(header, 0, 0);

        // 2. Wi-Fi Card
        var wifiCard = MakeCard(new(0, 0, 0, 10));
        var wifiTop = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        wifiTop.ColumnStyles.Add(new(SizeType.Percent, 100));
        wifiTop.ColumnStyles.Add(new(SizeType.AutoSize));
        wifiLine.AutoEllipsis = true;
        wifiLine.Margin = new(0, 4, 8, 2);
        refreshBtn.Height = 26;
        refreshBtn.MinimumSize = new(30, 26);
        refreshBtn.Padding = new(6, 0, 6, 0);
        refreshBtn.Margin = new(0);
        wifiTop.Controls.Add(wifiLine, 0, 0);
        wifiTop.Controls.Add(refreshBtn, 1, 0);

        dfsBar.Padding = new(0, 4, 0, 0);
        dfsChannelBtn.Height = 24;
        dfsChannelBtn.MinimumSize = new(0, 24);
        dfsChannelBtn.Font = Theme.Font(8.5f, true);
        dfsChannelBtn.Padding = new(8, 0, 8, 0);
        dfsChannelBtn.Margin = new(0);
        dfsChannelBtn.Dock = DockStyle.Right;
        dfsHint.Dock = DockStyle.Fill;
        dfsHint.TextAlign = ContentAlignment.MiddleLeft;
        dfsBar.Controls.Add(dfsHint);
        dfsBar.Controls.Add(dfsChannelBtn);

        notifyConfigBtn.Height = 24;
        notifyConfigBtn.MinimumSize = new(0, 24);
        notifyConfigBtn.Font = Theme.Font(8.5f, true);
        notifyConfigBtn.Padding = new(8, 0, 8, 0);
        notifyConfigBtn.Margin = new(0);
        notifyConfigBtn.Dock = DockStyle.Right;
        gearUpLine.Dock = DockStyle.Fill;
        gearUpLine.AutoEllipsis = true;
        gearUpLine.TextAlign = ContentAlignment.MiddleLeft;
        gearUpLine.Margin = Padding.Empty;
        gearUpBar.Controls.Add(gearUpLine);
        gearUpBar.Controls.Add(notifyConfigBtn);

        wifiCard.Controls.Add(gearUpBar);
        wifiCard.Controls.Add(dfsBar);
        wifiCard.Controls.Add(wifiTop);
        root.Controls.Add(wifiCard, 0, 1);

        // 3. Hero Button
        heroBtn.Dock = DockStyle.Fill;
        heroBtn.Height = 54;
        heroBtn.MinimumSize = new(0, 54);
        heroBtn.Font = Theme.Font(11.5f, true);
        heroBtn.Margin = new(0, 0, 0, 12);
        root.Controls.Add(heroBtn, 0, 2);

        // 4. Option Cards Stack
        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        cards.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) cards.RowStyles.Add(new(SizeType.Percent, 25));

        cards.Controls.Add(BuildOptionCard(chkGameMode, lblGameMode, badgeGameMode, subGameMode), 0, 0);

        driverDetailBtn.Height = 26;
        driverDetailBtn.MinimumSize = new(0, 26);
        driverDetailBtn.Padding = new(8, 0, 8, 0);
        driverDetailBtn.Margin = new(8, 0, 0, 0);
        cards.Controls.Add(BuildOptionCard(chkDriver, lblDriver, badgeDriver, subDriver, driverDetailBtn), 0, 1);

        dscpCombo.Items.AddRange(new object[] { "46 · EF", "34 · AF41" });
        browseExeBtn.Height = 26;
        browseExeBtn.MinimumSize = new(0, 26);
        browseExeBtn.Padding = new(8, 0, 8, 0);
        browseExeBtn.Margin = new(0, 1, 8, 0);
        var dscpBody = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, BackColor = Theme.Panel, Margin = new(20, 4, 0, 0)
        };
        dscpBody.Controls.AddRange(new Control[] { exeBox, browseExeBtn, dscpCombo });
        cards.Controls.Add(BuildOptionCard(chkDscp, lblDscp, badgeDscp, dscpBody), 0, 2);

        editBgBtn.Height = 26;
        editBgBtn.MinimumSize = new(0, 26);
        editBgBtn.Padding = new(8, 0, 8, 0);
        editBgBtn.Margin = new(8, 0, 0, 0);
        cards.Controls.Add(BuildOptionCard(chkBgThrottle, lblBgThrottle, badgeBgThrottle, subBgThrottle, editBgBtn), 0, 3);

        root.Controls.Add(cards, 0, 3);

        // 5. Footer Buttons
        var footer = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new(0, 8, 0, 6) };
        footer.ColumnStyles.Add(new(SizeType.Percent, 50));
        footer.ColumnStyles.Add(new(SizeType.Percent, 50));
        channelGuideBtn.Dock = DockStyle.Fill;
        channelGuideBtn.Margin = new(0, 0, 5, 0);
        restoreAllBtn.Dock = DockStyle.Fill;
        restoreAllBtn.Margin = new(5, 0, 0, 0);
        footer.Controls.Add(channelGuideBtn, 0, 0);
        footer.Controls.Add(restoreAllBtn, 1, 0);
        root.Controls.Add(footer, 0, 4);

        // 6. Status Line
        statusLabel.AutoSize = false;
        statusLabel.AutoEllipsis = true;
        statusLabel.Dock = DockStyle.Fill;
        statusLabel.Margin = new(2, 2, 2, 0);
        root.Controls.Add(statusLabel, 0, 5);

        Controls.Add(root);
    }

    static Panel MakeCard(Padding margin) => new()
    {
        Dock = DockStyle.Fill, AutoSize = true, BackColor = Theme.Panel,
        Padding = new(12, 9, 12, 9), Margin = margin
    };

    static Panel BuildOptionCard(CheckBox check, Label titleLabel, Label badge, Control bodyControl, Button? actionBtn = null)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new(12, 8, 12, 6), Margin = new(0, 0, 0, 8)
        };
        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = actionBtn != null ? 3 : 2, BackColor = Theme.Panel };
        top.ColumnStyles.Add(new(SizeType.Percent, 100));
        top.ColumnStyles.Add(new(SizeType.AutoSize));
        if (actionBtn != null) top.ColumnStyles.Add(new(SizeType.AutoSize));

        var leftGroup = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, BackColor = Theme.Panel, Margin = Padding.Empty
        };
        titleLabel.Click += (_, _) => { if (check.Enabled) check.Checked = !check.Checked; };
        leftGroup.Controls.Add(check);
        leftGroup.Controls.Add(titleLabel);

        badge.Margin = new(4, 5, 0, 0);
        top.Controls.Add(leftGroup, 0, 0);
        top.Controls.Add(badge, 1, 0);
        if (actionBtn != null) top.Controls.Add(actionBtn, 2, 0);

        if (bodyControl is Label lbl)
        {
            lbl.Dock = DockStyle.Top;
            lbl.AutoSize = false;
            lbl.Height = 20;
            lbl.AutoEllipsis = true;
            lbl.Padding = new(22, 2, 0, 0);
            lbl.Margin = Padding.Empty;
        }
        card.Controls.Add(bodyControl);
        card.Controls.Add(top);
        return card;
    }

    void WireEvents()
    {
        chkGameMode.Checked = settings.AutoGameMode;
        chkDriver.Checked = settings.AutoDriver;
        chkDscp.Checked = settings.AutoDscp;
        chkBgThrottle.Checked = settings.AutoBgThrottle;
        exeBox.Text = settings.GameExecutable;
        dscpCombo.SelectedIndex = settings.DscpValue == 34 ? 1 : 0;

        void PersistSettings()
        {
            settings = settings with
            {
                AutoGameMode = chkGameMode.Checked,
                AutoDriver = chkDriver.Checked,
                AutoDscp = chkDscp.Checked,
                AutoBgThrottle = chkBgThrottle.Checked,
                GameExecutable = exeBox.Text.Trim(),
                DscpValue = dscpCombo.SelectedIndex == 1 ? 34 : 46
            };
            store.SaveSettings(settings);
        }

        chkGameMode.CheckedChanged += (_, _) => PersistSettings();
        chkDriver.CheckedChanged += (_, _) => PersistSettings();
        chkDscp.CheckedChanged += (_, _) => PersistSettings();
        chkBgThrottle.CheckedChanged += (_, _) => PersistSettings();
        dscpCombo.SelectionChangeCommitted += (_, _) => PersistSettings();
        exeBox.Leave += (_, _) => PersistSettings();

        elevateBtn.Click += (_, _) => RelaunchAsAdmin();
        refreshBtn.Click += (_, _) => _ = PollMonitorTick(forceRefresh: true);
        dfsChannelBtn.Click += (_, _) => OpenChannelDialog();
        channelGuideBtn.Click += (_, _) => OpenChannelDialog();
        driverDetailBtn.Click += (_, _) => OpenDriverDialog();
        browseExeBtn.Click += (_, _) => PickGameExe(PersistSettings);
        editBgBtn.Click += (_, _) => EditBgApps();
        notifyConfigBtn.Click += (_, _) => EditNotificationSettings();

        heroBtn.Click += async (_, _) => await RunBusy(() => ToggleOptimization(false));
        restoreAllBtn.Click += async (_, _) => await RunBusy(ConfirmAndRestoreAll);
    }

    async Task OnStartup()
    {
        try
        {
            if (await orchestrator.RecoverCrashBackups() is { } recovered)
                SetStatus("Đã khôi phục tự động sau lần chạy trước: " + recovered, StatusTone.Neutral);
            if (WifiInfo.IsAdmin)
                await orchestrator.Qos.SyncActiveState();

            latestGearUp = await Task.Run(() => gearUpMonitor.Poll(settings.GameExecutable));
            RefreshState();

            if (smoke)
            {
                PerformLayout();
                using (var bmp = new Bitmap(Width, Height))
                {
                    DrawToBitmap(bmp, new Rectangle(Point.Empty, Size));
                    bmp.Save(Path.Combine(store.Root, "main.png"));
                }
                if (wifiLine.Text.Length == 0) throw new InvalidOperationException("UI chưa hiển thị thông tin Wi-Fi.");
                if (LastIdentityHr != 0) throw new InvalidOperationException($"SHGetPropertyStoreForWindow trả về HRESULT {LastIdentityHr:X}.");
                File.WriteAllText(Path.Combine(store.Root, "ui-result.txt"),
                    $"PASS: Single-screen UI rendered ({Width}x{Height}), AppId HR=0, Wi-Fi='{wifiLine.Text}', GearUP='{gearUpLine.Text}'.");
                Close();
                return;
            }

            if (latestGearUp.State == GearUpState.Boosting &&
                !orchestrator.IsSessionActive &&
                settings.AutoOptimizeOnGearUp &&
                WifiInfo.IsAdmin &&
                currentWifi != null)
            {
                await RunBusy(() => ToggleOptimization(fromAutoGearUp: true));
            }
            else if (latestGearUp.State == GearUpState.ConnectionError)
            {
                notifier?.Notify("gearup_err", "Cảnh báo GearUP / Kết nối", latestGearUp.Detail, ToolTipIcon.Error, 20);
            }

            monitorTimer = new System.Windows.Forms.Timer { Interval = 3500 };
            monitorTimer.Tick += async (_, _) => await PollMonitorTick();
            monitorTimer.Start();
        }
        catch (Exception ex)
        {
            SetStatus("Lỗi: " + ex.Message, StatusTone.Error);
            if (smoke)
            {
                SmokeExitCode = 1;
                File.AppendAllText(Path.Combine(store.Root, "error.log"), $"[{DateTimeOffset.Now:O}] {ex}{Environment.NewLine}");
                Close();
            }
        }
    }

    void RefreshState()
    {
        bool admin = WifiInfo.IsAdmin;
        adminBadge.Text = admin ? "● Admin" : "● Cần quyền Admin";
        adminBadge.ForeColor = admin ? Theme.Green : Theme.Amber;
        elevateBtn.Visible = !admin;

        currentWifi = WifiInfo.FindWifi();
        if (currentWifi != null)
        {
            currentRadio = WifiInfo.ReadRadio(currentWifi, includeAp: true);
            string phy = currentRadio.PhyType ?? "Wi-Fi";
            string band = currentRadio.Band ?? "—";
            string ch = currentRadio.Channel is { } c ? (currentRadio.IsDfs ? $"Kênh {c} (DFS)" : $"Kênh {c}") : "Kênh —";
            string rssi = currentRadio.Rssi is { } r ? $"{r} dBm" : "—";
            string spd = currentRadio.TxMbps is { } tx ? $"{tx:0} Mb/s" : "—";
            wifiLine.Text = $"{phy} · {band} · {ch} · {rssi} · {spd}";
            dfsBar.Visible = currentRadio.IsDfs;

            var props = orchestrator.NicTuner.Read(currentWifi.Id);
            currentNicRecs = WifiAdapterTuner.Recommend(props);
            int need = currentNicRecs.Count(x => !x.AlreadyOptimal);
            badgeDriver.Text = currentNicRecs.Length == 0 ? "Không hỗ trợ" : need == 0 ? $"Đã tối ưu ({currentNicRecs.Length}/{currentNicRecs.Length})" : $"Cần chỉnh ({need} mục)";
            badgeDriver.ForeColor = need == 0 && currentNicRecs.Length > 0 ? Theme.Green : Theme.Amber;
            subDriver.Text = currentWifi.Description;
        }
        else
        {
            currentRadio = null;
            currentNicRecs = Array.Empty<NicRecommendation>();
            wifiLine.Text = "Chưa thấy kết nối Wi-Fi đang hoạt động.";
            dfsBar.Visible = false;
            badgeDriver.Text = "—";
            badgeDriver.ForeColor = Theme.Muted;
            subDriver.Text = "Hãy kết nối Wi-Fi rồi bấm làm mới (↻).";
        }

        bool gmActive = orchestrator.GameMode.Pending?.Active == true;
        badgeGameMode.Text = gmActive ? "Đang bật" : "Đang tắt";
        badgeGameMode.ForeColor = gmActive ? Theme.Green : Theme.Muted;

        var qosCur = orchestrator.Qos.Current;
        badgeDscp.Text = qosCur?.Active == true
            ? (qosCur.ExtraPolicyNames?.Length > 0 ? $"DSCP {qosCur.DscpValue} (+GearUP)" : $"DSCP {qosCur.DscpValue}")
            : "Chưa bật";
        badgeDscp.ForeColor = qosCur?.Active == true ? Theme.Green : Theme.Muted;

        bool thActive = orchestrator.Throttle.Current?.Active == true;
        badgeBgThrottle.Text = thActive ? $"Giới hạn {settings.ThrottleMbps} Mb/s" : "Tắt";
        badgeBgThrottle.ForeColor = thActive ? Theme.Green : Theme.Muted;
        lblBgThrottle.Text = $"Giới hạn tải nền ({settings.ThrottleMbps} Mb/s)";
        subBgThrottle.Text = settings.ThrottleApps;

        bool active = orchestrator.IsSessionActive;
        heroBtn.Text = active ? "ĐANG TỐI ƯU · BẤM ĐỂ TẮT & KHÔI PHỤC" : "BẬT TỐI ƯU WI-FI CHO GAME";
        if (trayToggleItem != null)
            trayToggleItem.Text = active ? "Tắt tối ưu & Khôi phục" : "Bật tối ưu Wi-Fi ngay";
        UpdateMonitorUi();

        bool canAct = !busy && !closing;
        heroBtn.Enabled = canAct && currentWifi != null;
        Theme.StyleButton(heroBtn, active ? Theme.Green : Theme.Accent, Theme.Base);
        restoreAllBtn.Enabled = canAct && (active || orchestrator.NicTuner.Backup != null || orchestrator.Qos.Current != null);
        channelGuideBtn.Enabled = canAct && currentWifi != null;
        dfsChannelBtn.Enabled = canAct && currentWifi != null;
        driverDetailBtn.Enabled = canAct && currentNicRecs.Length > 0;

        bool canEditOpts = canAct && !active;
        Color titleColor = canEditOpts ? Theme.Ink : Theme.Muted;
        foreach (var lbl in new[] { lblGameMode, lblDriver, lblDscp, lblBgThrottle })
            lbl.ForeColor = titleColor;
        chkGameMode.Enabled = canEditOpts;
        chkDriver.Enabled = canEditOpts;
        chkDscp.Enabled = canEditOpts;
        chkBgThrottle.Enabled = canEditOpts;
        exeBox.ReadOnly = !canEditOpts;
        exeBox.ForeColor = titleColor;
        browseExeBtn.Enabled = canEditOpts;
        dscpCombo.Enabled = canEditOpts;
        editBgBtn.Enabled = canEditOpts;
    }

    async Task RunBusy(Func<Task> action)
    {
        if (busy || closing) return;
        busy = true;
        RefreshState();
        try { await action(); }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception ex) { SetStatus("Lỗi: " + ex.Message, StatusTone.Error); }
        finally
        {
            busy = false;
            RefreshState();
        }
    }

    async Task ToggleOptimization(bool fromAutoGearUp = false)
    {
        if (orchestrator.IsSessionActive)
        {
            if (latestGearUp?.State == GearUpState.Boosting) userDisabledDuringBoost = true;
            lastOptHasError = false;
            string msg = await orchestrator.DisableSession(p => SetStatus(p, StatusTone.Neutral));
            SetStatus(msg, StatusTone.Neutral);
            notifier?.Notify("opt_off", "Đã tắt tối ưu Wi-Fi", msg, ToolTipIcon.Info, 10);
            return;
        }
        if (currentWifi == null) throw new InvalidOperationException("Chưa thấy kết nối Wi-Fi.");
        if (!WifiInfo.IsAdmin) throw new InvalidOperationException("Hãy bấm 'Nâng quyền' ở góc trên để chạy với quyền Quản trị.");

        userDisabledDuringBoost = false;
        settings = settings with
        {
            AutoGameMode = chkGameMode.Checked,
            AutoDriver = chkDriver.Checked,
            AutoDscp = chkDscp.Checked,
            AutoBgThrottle = chkBgThrottle.Checked,
            GameExecutable = exeBox.Text.Trim(),
            DscpValue = dscpCombo.SelectedIndex == 1 ? 34 : 46
        };
        store.SaveSettings(settings);

        var result = await orchestrator.EnableAll(currentWifi, settings, p => SetStatus(p, StatusTone.Neutral));
        lastOptHasError = result.HasErrors;
        SetStatus(result.Summary, result.HasErrors ? StatusTone.Error : StatusTone.Success);
        if (result.HasErrors)
        {
            notifier?.Notify("opt_err", "Lỗi tối ưu mạng", result.Summary, ToolTipIcon.Error, 15);
        }
        else if (fromAutoGearUp)
        {
            notifier?.Notify("opt_gearup", "GearUP đang Boost — đã tự tối ưu Wi-Fi!", result.Summary, ToolTipIcon.Info, 15);
        }
        else
        {
            notifier?.Notify("opt_ok", "Đã tối ưu mạng xong", result.Summary, ToolTipIcon.Info, 15);
        }
    }

    async Task ConfirmAndRestoreAll()
    {
        if (MessageBox.Show(this,
            "Khôi phục toàn bộ Driver Wi-Fi, DSCP QoS, Power Plan và WLAN về mặc định ban đầu?",
            "Khôi phục mặc định", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        if (!WifiInfo.IsAdmin && (orchestrator.NicTuner.Backup != null || orchestrator.Qos.Current != null || orchestrator.Throttle.Current != null))
            throw new InvalidOperationException("Cần quyền Quản trị để gỡ Driver/QoS. Hãy bấm 'Nâng quyền' ở góc trên.");

        if (latestGearUp?.State == GearUpState.Boosting) userDisabledDuringBoost = true;
        lastOptHasError = false;
        string msg = await orchestrator.RestoreAllDefaults(p => SetStatus(p, StatusTone.Neutral));
        SetStatus(msg, StatusTone.Neutral);
        notifier?.Notify("opt_restore", "Đã khôi phục tất cả mặc định", msg, ToolTipIcon.Info, 10);
    }

    void UpdateMonitorUi()
    {
        notifyConfigBtn.Text = settings.EnableNotifications ? "Thông báo: Bật" : "Thông báo: Tắt";
        if (trayNotifyItem != null)
            trayNotifyItem.Text = settings.EnableNotifications ? "Thông báo: Đang bật" : "Thông báo: Đang tắt";

        var st = latestGearUp;
        if (st == null)
        {
            gearUpLine.Text = "● GearUP: Đang kiểm tra…";
            gearUpLine.ForeColor = Theme.Muted;
        }
        else
        {
            gearUpLine.Text = "● GearUP: " + st.ShortText;
            gearUpLine.ForeColor = st.State switch
            {
                GearUpState.Boosting => Theme.Green,
                GearUpState.ConnectionError => Theme.Rose,
                GearUpState.Idle => Theme.Accent,
                _ => Theme.Muted
            };
        }

        bool active = orchestrator.IsSessionActive;
        bool hasError = lastOptHasError || st?.State == GearUpState.ConnectionError || (active && wifiDropAlerted);
        TrayHealth health = hasError ? TrayHealth.WarningError : active ? TrayHealth.ActiveOk : TrayHealth.Idle;
        string tooltip = st?.State == GearUpState.ConnectionError
            ? "Wi-Fi Optimizer · Lỗi GearUP/Mạng"
            : active && st?.State == GearUpState.Boosting
                ? "Wi-Fi Optimizer · Đang tối ưu + GearUP Boost"
                : active
                    ? "Wi-Fi Optimizer · Đang tối ưu"
                    : "Wi-Fi Game Optimizer";
        notifier?.SetTrayHealth(health, tooltip);
    }

    async Task PollMonitorTick(bool forceRefresh = false)
    {
        if (polling || closing) return;
        polling = true;
        try
        {
            var prev = latestGearUp;
            var st = await Task.Run(() => gearUpMonitor.Poll(settings.GameExecutable), shutdown.Token);
            if (closing) return;
            latestGearUp = st;

            if (orchestrator.IsSessionActive)
            {
                if (!st.WifiOk)
                {
                    wifiDropStreak++;
                    if (wifiDropStreak >= 2 && !wifiDropAlerted)
                    {
                        wifiDropAlerted = true;
                        notifier?.Notify("wifi_drop", "Cảnh báo mạng Wi-Fi",
                            "Mất kết nối Wi-Fi hoặc không thông tới Router!", ToolTipIcon.Error, 30);
                    }
                }
                else
                {
                    if (wifiDropAlerted)
                    {
                        wifiDropAlerted = false;
                        notifier?.Notify("wifi_ok", "Wi-Fi đã kết nối lại",
                            "Kết nối Wi-Fi và Router đã ổn định trở lại.", ToolTipIcon.Info, 15);
                    }
                    wifiDropStreak = 0;
                }
            }
            else
            {
                wifiDropStreak = 0;
                wifiDropAlerted = false;
            }

            if (st.State == GearUpState.ConnectionError && st.StateChanged)
            {
                lastOptHasError = false;
                SetStatus("Cảnh báo GearUP: " + st.Detail, StatusTone.Error);
                notifier?.Notify("gearup_err", "Cảnh báo GearUP / Kết nối", st.Detail, ToolTipIcon.Error, 20);
            }
            else if (st.State == GearUpState.Boosting)
            {
                if (prev?.State == GearUpState.ConnectionError)
                {
                    SetStatus("GearUP đã ổn định trở lại.", StatusTone.Success);
                    notifier?.Notify("gearup_recover", "GearUP đã ổn định trở lại", st.Detail, ToolTipIcon.Info, 15);
                }
                else if (prev?.State != GearUpState.Boosting)
                {
                    if (!orchestrator.IsSessionActive && !busy && !userDisabledDuringBoost)
                    {
                        if (settings.AutoOptimizeOnGearUp && WifiInfo.IsAdmin && currentWifi != null)
                        {
                            await RunBusy(() => ToggleOptimization(fromAutoGearUp: true));
                        }
                        else
                        {
                            notifier?.Notify("gearup_remind", "GearUP đang bật Boost",
                                "Bấm vào đây để mở Wi-Fi Game Optimizer và bật tối ưu Wi-Fi ngay!", ToolTipIcon.Info, 30);
                        }
                    }
                    else if (orchestrator.IsSessionActive)
                    {
                        notifier?.Notify("combo_ok", "Combo tối ưu sẵn sàng",
                            "Wi-Fi đã tối ưu + GearUP đang Boost ổn định.", ToolTipIcon.Info, 20);
                    }
                }
            }
            else if (st.State == GearUpState.Idle && prev?.State == GearUpState.Boosting)
            {
                userDisabledDuringBoost = false;
                notifier?.Notify("gearup_stop", "GearUP đã dừng Boost",
                    "Phiên Boost của GearUP vừa kết thúc.", ToolTipIcon.Info, 15);
            }
            else if (st.State == GearUpState.NotRunning && prev?.State == GearUpState.Boosting)
            {
                userDisabledDuringBoost = false;
            }

            if (forceRefresh || !busy) RefreshState();
            else UpdateMonitorUi();
        }
        catch (OperationCanceledException) { }
        catch { }
        finally { polling = false; }
    }

    void EditNotificationSettings()
    {
        using var dlg = new Form
        {
            Text = "Cài đặt Thông báo & GearUP", Size = new(470, 235), StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Base, ForeColor = Theme.Ink, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, Font = Theme.Font(9.5f), Padding = new(16)
        };
        CheckBox MakeOpt(string label, bool val) => new()
        {
            Text = label, Checked = val, AutoSize = true, ForeColor = Theme.Ink,
            Font = Theme.Font(9.5f), UseMnemonic = false, Cursor = Cursors.Hand, Margin = new(0, 0, 0, 10)
        };
        var cNotify = MakeOpt("Hiện thông báo góc màn hình (Tối ưu xong, GearUP, Lỗi mạng)", settings.EnableNotifications);
        var cAutoBoost = MakeOpt("Tự bật Tối ưu Wi-Fi khi GearUP bắt đầu Boost", settings.AutoOptimizeOnGearUp);
        var cDscpGearUp = MakeOpt("Ưu tiên DSCP 46 cho cả gearup_booster.exe", settings.AutoDscpGearUp);
        var save = Theme.Button("Lưu", true);
        var cancel = Theme.Button("Hủy");
        save.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;

        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        layout.Controls.AddRange(new Control[] { cNotify, cAutoBoost, cDscpGearUp });
        var btns = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new(0, 8, 0, 0) };
        btns.Controls.AddRange(new Control[] { save, cancel });
        layout.Controls.Add(btns);
        dlg.Controls.Add(layout);
        dlg.AcceptButton = save;
        dlg.CancelButton = cancel;

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            settings = settings with
            {
                EnableNotifications = cNotify.Checked,
                AutoOptimizeOnGearUp = cAutoBoost.Checked,
                AutoDscpGearUp = cDscpGearUp.Checked
            };
            store.SaveSettings(settings);
            RefreshState();
        }
    }

    void PickGameExe(Action onSave)
    {
        using var dlg = new System.Windows.Forms.OpenFileDialog { Filter = "Game Executable (*.exe)|*.exe", Title = "Chọn tệp .exe của game" };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            exeBox.Text = Path.GetFileName(dlg.FileName);
            onSave();
            RefreshState();
        }
    }

    void EditBgApps()
    {
        using var dlg = new Form
        {
            Text = "Ứng dụng nền cần giới hạn", Size = new(460, 230), StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Base, ForeColor = Theme.Ink, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, Font = Theme.Font(9.5f), Padding = new(16)
        };
        var apps = Theme.Text(settings.ThrottleApps, 410);
        var mbps = Theme.Text(settings.ThrottleMbps.ToString(), 90);
        var save = Theme.Button("Lưu", true);
        var cancel = Theme.Button("Hủy");
        save.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;

        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        layout.Controls.Add(Theme.Label("Danh sách tệp .exe (cách nhau bằng dấu phẩy):", 9, true));
        layout.Controls.Add(apps);
        layout.Controls.Add(Theme.Label("Giới hạn tối đa mỗi app (Mb/s, từ 1 đến 100):", 9, true));
        layout.Controls.Add(mbps);
        var btns = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        btns.Controls.AddRange(new Control[] { save, cancel });
        layout.Controls.Add(btns);
        dlg.Controls.Add(layout);
        dlg.AcceptButton = save;
        dlg.CancelButton = cancel;

        if (dlg.ShowDialog(this) == DialogResult.OK && int.TryParse(mbps.Text.Trim(), out int cap) && cap is >= 1 and <= 100)
        {
            settings = settings with { ThrottleApps = apps.Text.Trim(), ThrottleMbps = cap };
            store.SaveSettings(settings);
            RefreshState();
        }
    }

    void OpenDriverDialog()
    {
        using var dlg = new Form
        {
            Text = "Chi tiết Driver Wi-Fi", Size = new(680, 380), StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Base, ForeColor = Theme.Ink, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, Font = Theme.Font(9.5f), Padding = new(14)
        };
        var grid = Theme.Grid(("Thông số", 150), ("Hiện tại", 105), ("Đề xuất", 105), ("Trạng thái", 90), ("Lý do", 210));
        foreach (var r in currentNicRecs)
        {
            int row = grid.Rows.Add(r.DisplayName, r.CurrentDisplay, r.RecommendedDisplay, r.AlreadyOptimal ? "Đã tối ưu" : "Cần chỉnh", r.Reason);
            grid.Rows[row].Cells[3].Style.ForeColor = r.AlreadyOptimal ? Theme.Green : Theme.Amber;
        }
        var restoreBtn = Theme.Button("Khôi phục gốc Driver");
        restoreBtn.Enabled = orchestrator.NicTuner.Backup != null && WifiInfo.IsAdmin && !orchestrator.IsSessionActive;
        restoreBtn.Click += async (_, _) =>
        {
            restoreBtn.Enabled = false;
            try
            {
                await orchestrator.NicTuner.Restore();
                SetStatus("Đã khôi phục Driver Wi-Fi về mặc định.", StatusTone.Neutral);
                dlg.Close();
                RefreshState();
            }
            catch (Exception ex) { SetStatus("Lỗi: " + ex.Message, StatusTone.Error); restoreBtn.Enabled = true; }
        };
        var closeBtn = Theme.Button("Đóng");
        closeBtn.Click += (_, _) => dlg.Close();
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        bar.Controls.AddRange(new Control[] { closeBtn, restoreBtn });
        dlg.Controls.Add(grid);
        dlg.Controls.Add(bar);
        dlg.ShowDialog(this);
    }

    void OpenChannelDialog()
    {
        if (currentWifi == null) return;
        using var dlg = new Form
        {
            Text = "Gợi ý kênh Wi-Fi sạch cho Router", Size = new(660, 440), StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Base, ForeColor = Theme.Ink, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, Font = Theme.Font(9.5f), Padding = new(14)
        };
        var recLbl = Theme.Label("Đang đọc danh sách kênh Wi-Fi xung quanh…", 10, true, Theme.Accent);
        recLbl.MaximumSize = new(610, 0);
        var grid = Theme.Grid(("Băng tần", 62), ("Kênh", 52), ("DFS", 46), ("Cùng kênh", 70), ("Chồng lấn", 70), ("Điểm", 56), ("Nhận xét", 180));
        var scanBtn = Theme.Button("Quét chủ động (3,5s)", true);
        var closeBtn = Theme.Button("Đóng");
        closeBtn.Click += (_, _) => dlg.Close();

        async Task LoadScan(bool active)
        {
            scanBtn.Enabled = false;
            try
            {
                var rep = await Task.Run(() => WifiChannelAdvisor.Scan(currentWifi, active, shutdown.Token), shutdown.Token);
                recLbl.Text = rep.Recommendation;
                recLbl.ForeColor = rep.CurrentIsDfs ? Theme.Amber : Theme.Green;
                grid.Rows.Clear();
                foreach (var s in rep.Scores5Ghz.Take(10).Concat(rep.Scores24Ghz))
                {
                    int row = grid.Rows.Add(s.Band, s.IsCurrent ? $"{s.Channel} ★" : s.Channel.ToString(),
                        s.IsDfs ? "DFS" : "Không", s.CoChannelAps, s.OverlapAps, s.InterferenceScore.ToString("0.0"), s.Note);
                    if (s.IsCurrent) grid.Rows[row].DefaultCellStyle.ForeColor = Theme.Accent;
                    else if (s.IsDfs) grid.Rows[row].DefaultCellStyle.ForeColor = Theme.Amber;
                }
            }
            catch (Exception ex) { recLbl.Text = "Lỗi: " + ex.Message; recLbl.ForeColor = Theme.Rose; }
            finally { scanBtn.Enabled = true; }
        }

        scanBtn.Click += async (_, _) => await LoadScan(true);
        var topBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown };
        topBar.Controls.Add(recLbl);
        var botBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        botBar.Controls.AddRange(new Control[] { closeBtn, scanBtn });
        dlg.Controls.Add(grid);
        dlg.Controls.Add(topBar);
        dlg.Controls.Add(botBar);
        dlg.Shown += async (_, _) => await LoadScan(false);
        dlg.ShowDialog(this);
    }

    void SetStatus(string text, StatusTone tone)
    {
        if (InvokeRequired) { BeginInvoke(() => SetStatus(text, tone)); return; }
        statusLabel.Text = text;
        statusLabel.ForeColor = tone switch
        {
            StatusTone.Success => Theme.Green,
            StatusTone.Error => Theme.Rose,
            _ => Theme.Muted
        };
    }

    void RelaunchAsAdmin()
    {
        try
        {
            string exe = Environment.GetEnvironmentVariable("WIFI_OPTIMIZER_EXE") ?? Application.ExecutablePath;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch (Exception ex) { SetStatus("Không nâng quyền được: " + ex.Message, StatusTone.Error); }
    }

    static string ResolveExePath()
    {
        string? envExe = Environment.GetEnvironmentVariable("WIFI_OPTIMIZER_EXE");
        if (!string.IsNullOrWhiteSpace(envExe) && File.Exists(envExe)) return envExe;
        string sibling = Path.Combine(AppContext.BaseDirectory, "WiFiGameOptimizer.exe");
        return File.Exists(sibling) ? sibling : Application.ExecutablePath;
    }

    static Icon? LoadAppIcon()
    {
        try
        {
            string exe = ResolveExePath();
            return File.Exists(exe) ? Icon.ExtractAssociatedIcon(exe) : null;
        }
        catch { return null; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        LastIdentityHr = TaskbarIdentity.ApplyWindowIdentity(Handle, ResolveExePath());
    }

    void BuildTray()
    {
        if (smoke)
        {
            notifier = new NotificationService(null, Icon, () => false);
            return;
        }
        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("Mở cửa sổ", null, (_, _) => ShowFromTray());
        trayToggleItem = new ToolStripMenuItem("Bật tối ưu Wi-Fi ngay", null, async (_, _) =>
        {
            ShowFromTray();
            await RunBusy(() => ToggleOptimization(false));
        });
        trayNotifyItem = new ToolStripMenuItem("", null, (_, _) =>
        {
            settings = settings with { EnableNotifications = !settings.EnableNotifications };
            store.SaveSettings(settings);
            RefreshState();
        });
        var exitItem = new ToolStripMenuItem("Thoát & Khôi phục gốc", null, (_, _) => ExitAndRestore());
        menu.Items.AddRange(new ToolStripItem[] { openItem, trayToggleItem, trayNotifyItem, new ToolStripSeparator(), exitItem });

        trayIcon = new NotifyIcon
        {
            Icon = Icon ?? SystemIcons.Application,
            Text = "Wi-Fi Game Optimizer",
            ContextMenuStrip = menu,
            Visible = true
        };
        trayIcon.DoubleClick += (_, _) => ShowFromTray();
        trayIcon.BalloonTipClicked += (_, _) => ShowFromTray();
        notifier = new NotificationService(trayIcon, Icon, () => settings.EnableNotifications);
    }

    public void ShowFromTray()
    {
        if (IsDisposed || closing) return;
        if (InvokeRequired) { BeginInvoke(ShowFromTray); return; }
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        TopMost = true;
        TopMost = false;
    }

    void ExitAndRestore()
    {
        forceExit = true;
        Close();
    }

    void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        forceExit = true;
        CleanupTransientSync();
    }

    void CleanupTransientSync()
    {
        if (orchestrator.IsSessionActive)
        {
            try { orchestrator.DisableSession().GetAwaiter().GetResult(); }
            catch { }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;
        if (!smoke && !forceExit && e.CloseReason == CloseReason.UserClosing &&
            settings.MinimizeToTrayWhenActive && orchestrator.IsSessionActive)
        {
            e.Cancel = true;
            Hide();
            if (trayIcon != null && !trayTipShown)
            {
                trayTipShown = true;
                trayIcon.ShowBalloonTip(2500, "Wi-Fi Game Optimizer",
                    "Ứng dụng đang chạy nền ở khay hệ thống để giữ Wi-Fi Game Mode khi chơi game.", ToolTipIcon.Info);
            }
            return;
        }
        closing = true;
        monitorTimer?.Stop();
        shutdown.Cancel();
        CleanupTransientSync();
        DisposeTrayAndNotifier();
    }

    void DisposeTrayAndNotifier()
    {
        if (trayIcon != null)
        {
            trayIcon.Visible = false;
            trayIcon.Icon = null;
            trayIcon.Dispose();
            trayIcon = null;
        }
        notifier?.Dispose();
        notifier = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnding -= OnSessionEnding;
            monitorTimer?.Stop();
            monitorTimer?.Dispose();
            monitorTimer = null;
            DisposeTrayAndNotifier();
            shutdown.Dispose();
        }
        base.Dispose(disposing);
    }
}
