using Microsoft.Win32;
using System;
using System.Collections.Generic;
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
    readonly bool startInTray;
    readonly CancellationTokenSource shutdown = new();
    readonly ToolTip toolTip = new() { AutoPopDelay = 8000, InitialDelay = 400, ReshowDelay = 200 };

    OptimizerSettings settings;
    WifiAdapter? currentWifi;
    WifiRadioStatus? currentRadio;
    NicRecommendation[] cachedNicRecs = Array.Empty<NicRecommendation>();
    Guid? cachedNicAdapterId;
    readonly GearUpMonitor gearUpMonitor = new(new WindowsGearUpProbe());
    System.Windows.Forms.Timer? monitorTimer;
    WlanNotificationWatcher? wlanWatcher;
    NotificationService? notifier;
    GearUpStatus? latestGearUp;

    bool startupStarted;
    bool firstShowHandled;
    bool busy, closing, forceExit, trayTipShown, polling, lastOptHasError;
    bool userDisabledDuringSession;
    bool sawGameOrBoostInSession;
    DateTimeOffset? idleSinceUtc;
    int pingPaceCounter;
    int wifiDropStreak;
    bool wifiDropAlerted;
    int modalDepth;
    bool nextRefreshForceNic;
    bool wasMinimized;

    NotifyIcon? trayIcon;
    ContextMenuStrip? trayMenu;
    ToolStripMenuItem? trayToggleItem;
    ToolStripMenuItem? trayPauseThrottleItem;
    readonly ContextMenuStrip browseMenu = new();

    Icon? dotGreenIcon;
    Icon? dotRedIcon;
    int overlayState = -1; // -1 unset, 0 none, 1 active, 2 error

    readonly Label adminBadge = Theme.Label("", 8.5f, true, Theme.Green);
    readonly Button elevateBtn = Theme.Button("Nâng quyền");
    readonly Button settingsBtn = Theme.Button("⚙");
    readonly Label wifiLine = Theme.Label("Đang kiểm tra Wi-Fi…", 10, true, Theme.Ink);
    readonly Button refreshBtn = Theme.Button("↻");
    readonly Panel dfsBar = new() { Dock = DockStyle.Top, Height = 30, BackColor = Theme.Panel, Visible = false };
    readonly Label dfsHint = Theme.Label("Đang ở kênh DFS — dễ giật khi gặp radar", 9, false, Theme.Amber);
    readonly Button dfsChannelBtn = Theme.Button("Gợi ý kênh");
    readonly Panel gearUpBar = new() { Dock = DockStyle.Top, Height = 28, BackColor = Theme.Panel, Padding = new(0, 4, 0, 0) };
    readonly Label gearUpLine = Theme.Label("● GearUP: Đang kiểm tra…", 9, false, Theme.Muted);
    readonly Button gearUpActionBtn = Theme.Button("Tối ưu ngay", true);

    readonly Button heroBtn = Theme.Button("BẬT TỐI ƯU WI-FI CHO GAME", true);

    readonly CheckBox chkGameMode = MakeCheck();
    readonly Label lblGameMode = MakeCheckTitle("Wi-Fi Game Mode");
    readonly Label badgeGameMode = Theme.Label("Đang tắt", 9, true, Theme.Muted);
    readonly Label subGameMode = Theme.Label("Tắt quét nền · Media Streaming · Power Max Perf · ASPM Off", 8.5f, false, Theme.Muted);

    readonly CheckBox chkDriver = MakeCheck();
    readonly Label lblDriver = MakeCheckTitle("Tối ưu Driver Wi-Fi");
    readonly Label badgeDriver = Theme.Label("—", 9, true, Theme.Muted);
    readonly Label subDriver = Theme.Label("Đang đọc thông số card Wi-Fi…", 8.5f, false, Theme.Muted);
    readonly Button driverDetailBtn = Theme.Button("Chi tiết");

    readonly CheckBox chkDscp = MakeCheck();
    readonly Label lblDscp = MakeCheckTitle("Ưu tiên gói Game (WMM/DSCP)");
    readonly Label badgeDscp = Theme.Label("Chưa bật", 9, true, Theme.Muted);
    readonly TextBox exeBox = Theme.Text("", 150);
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
    internal bool IsStartupInitializedForTest => startupStarted;
    bool IsTrayHidden => !Visible || WindowState == FormWindowState.Minimized;

    public MainForm(StateStore store, bool smoke, bool? startInTray = null)
    {
        this.store = store;
        this.smoke = smoke;
        this.startInTray = (startInTray ?? Program.StartInTrayRequested) && !smoke;
        settings = store.LoadSettings();
        orchestrator = new(store, new WindowsWifiRuntimeBackend(), new WindowsNicPropertyBackend(),
            new WindowsGameQosBackend(), new WindowsBgThrottleBackend());

        Text = $"Wi-Fi Game Optimizer {Program.AppVersion}";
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
        ApplyToolTips();
        Theme.ApplyDarkMenu(browseMenu);

        if (!smoke)
            Program.RequestGracefulExitAction = RequestGracefulExit;

        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        Shown += (_, _) => _ = EnsureStartupInitialized();

        if (this.startInTray && !IsHandleCreated)
            CreateHandle();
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

        // 1. Header (508px inner width — compact version tag + admin badge + elevate + gear settings)
        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Margin = new(0, 0, 0, 10) };
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.ColumnStyles.Add(new(SizeType.AutoSize));

        var titleGroup = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, AutoSize = true, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, BackColor = Theme.Base, Margin = Padding.Empty
        };
        var title = Theme.Label("Wi-Fi Game Optimizer", 13.5f, true, Theme.Ink);
        title.Margin = new(0, 1, 0, 0);
        var verTag = Theme.Label(Program.AppVersion, 8.5f, false, Theme.Muted);
        verTag.Margin = new(4, 6, 0, 0);
        titleGroup.Controls.Add(title);
        titleGroup.Controls.Add(verTag);

        adminBadge.Margin = new(4, 7, 4, 0);
        elevateBtn.Height = 26;
        elevateBtn.MinimumSize = new(0, 26);
        elevateBtn.Font = Theme.Font(8.5f, true);
        elevateBtn.Padding = new(7, 0, 7, 0);
        elevateBtn.Margin = new(0, 2, 4, 0);
        settingsBtn.Height = 26;
        settingsBtn.MinimumSize = new(28, 26);
        settingsBtn.Padding = new(5, 0, 5, 0);
        settingsBtn.Font = Theme.Font(10f, false);
        settingsBtn.Margin = new(0, 2, 0, 0);

        header.Controls.Add(titleGroup, 0, 0);
        header.Controls.Add(adminBadge, 1, 0);
        header.Controls.Add(elevateBtn, 2, 0);
        header.Controls.Add(settingsBtn, 3, 0);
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

        gearUpActionBtn.Height = 24;
        gearUpActionBtn.MinimumSize = new(0, 24);
        gearUpActionBtn.Font = Theme.Font(8.5f, true);
        gearUpActionBtn.Padding = new(8, 0, 8, 0);
        gearUpActionBtn.Margin = new(6, 0, 0, 0);
        gearUpActionBtn.Dock = DockStyle.Right;
        gearUpActionBtn.Visible = false;
        gearUpLine.Dock = DockStyle.Fill;
        gearUpLine.AutoEllipsis = true;
        gearUpLine.TextAlign = ContentAlignment.MiddleLeft;
        gearUpLine.Margin = Padding.Empty;
        gearUpBar.Controls.Add(gearUpLine);
        gearUpBar.Controls.Add(gearUpActionBtn);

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

    void ApplyToolTips()
    {
        toolTip.SetToolTip(settingsBtn, "Cài đặt (Thông báo, Tự động, Khởi động cùng Windows...)");
        toolTip.SetToolTip(elevateBtn, "Khởi động lại với quyền Quản trị (Administrator) để chỉnh Driver/QoS");
        toolTip.SetToolTip(refreshBtn, "Làm mới trạng thái Wi-Fi, driver và GearUP ngay");
        toolTip.SetToolTip(gearUpActionBtn, "Bật tối ưu Wi-Fi ngay khi GearUP đang Boost (không restart card)");
        toolTip.SetToolTip(heroBtn, "Bật hoặc tắt trọn bộ tối ưu Wi-Fi cho game chỉ với 1 bấm");
        toolTip.SetToolTip(driverDetailBtn, "Xem chi tiết thông số driver Wi-Fi và khôi phục mặc định");
        toolTip.SetToolTip(exeBox, "Danh sách tệp .exe game (cách nhau bằng dấu phẩy, vd: wwm.exe, valorant.exe)");
        toolTip.SetToolTip(browseExeBtn, "Chọn game từ cửa sổ đang chạy hoặc tệp .exe trên máy");
        toolTip.SetToolTip(dscpCombo, "Mức ưu tiên gói tin WMM/DSCP (khuyến nghị 46 · EF)");
        toolTip.SetToolTip(editBgBtn, "Chỉnh danh sách ứng dụng nền và mức giới hạn Mb/s");
        toolTip.SetToolTip(channelGuideBtn, "Quét phổ Wi-Fi xung quanh và gợi ý kênh sạch cho Router");
        toolTip.SetToolTip(restoreAllBtn, "Khôi phục toàn bộ Driver, QoS DSCP, WLAN và Power Plan về mặc định");
    }

    void WireEvents()
    {
        chkGameMode.Checked = settings.AutoGameMode;
        chkDriver.Checked = settings.AutoDriver;
        chkDscp.Checked = settings.AutoDscp;
        chkBgThrottle.Checked = settings.AutoBgThrottle;
        exeBox.Text = settings.GameExecutable;
        exeBox.PlaceholderText = "VD: valorant.exe, cs2.exe…";
        dscpCombo.SelectedIndex = settings.DscpValue == 34 ? 1 : 0;

        chkGameMode.CheckedChanged += (_, _) => PersistMainSettings();
        chkDriver.CheckedChanged += (_, _) => PersistMainSettings();
        chkDscp.CheckedChanged += (_, _) => PersistMainSettings();
        chkBgThrottle.CheckedChanged += (_, _) => PersistMainSettings();
        dscpCombo.SelectionChangeCommitted += (_, _) => PersistMainSettings();
        exeBox.Leave += (_, _) => PersistMainSettings();

        elevateBtn.Click += (_, _) => RelaunchAsAdmin();
        settingsBtn.Click += (_, _) => OpenSettingsDialog();
        refreshBtn.Click += (_, _) => _ = PollMonitorTick(forceRefresh: true);
        dfsChannelBtn.Click += (_, _) => OpenChannelDialog();
        channelGuideBtn.Click += (_, _) => OpenChannelDialog();
        driverDetailBtn.Click += (_, _) => OpenDriverDialog();
        browseExeBtn.Click += (_, _) => ShowBrowseExeMenu();
        editBgBtn.Click += (_, _) => EditBgApps();
        gearUpActionBtn.Click += async (_, _) => await RunBusy(() => ToggleOptimization(false));

        heroBtn.Click += async (_, _) => await RunBusy(() => ToggleOptimization(false));
        restoreAllBtn.Click += async (_, _) => await RunBusy(ConfirmAndRestoreAll);
    }

    void PersistMainSettings()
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

    protected override void SetVisibleCore(bool value)
    {
        if (!firstShowHandled && startInTray)
        {
            firstShowHandled = true;
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
            return;
        }
        firstShowHandled = true;
        base.SetVisibleCore(value);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyDarkTitleBar(Handle);
        LastIdentityHr = TaskbarIdentity.ApplyWindowIdentity(Handle, ResolveExePath());
        overlayState = -1;
        UpdateTaskbarOverlay();
        if (!startupStarted && !closing)
            BeginInvoke(() => _ = EnsureStartupInitialized());
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized)
        {
            wasMinimized = true;
            return;
        }
        if (wasMinimized && Visible)
        {
            wasMinimized = false;
            if (startupStarted && !closing)
                RefreshState(forceNicRead: false);
        }
    }

    async Task EnsureStartupInitialized()
    {
        if (startupStarted || closing || IsDisposed) return;
        startupStarted = true;
        await OnStartup();
    }

    async Task OnStartup()
    {
        try
        {
            if (await orchestrator.RecoverCrashBackups() is { } recovered)
            {
                lastOptHasError = orchestrator.HasPendingWifiRecovery;
                SetStatus(recovered, lastOptHasError ? StatusTone.Error : StatusTone.Neutral);
            }
            if (WifiInfo.IsAdmin)
                await orchestrator.Qos.SyncActiveState();

            latestGearUp = await Task.Run(() => gearUpMonitor.Poll(settings.GameExecutable, pingGateway: true));
            if (closing || IsDisposed) return;

            if (!IsTrayHidden || smoke)
                RefreshState(forceNicRead: true);
            else
            {
                currentWifi = WifiInfo.FindWifi();
                UpdateTrayAndTaskbarStatus();
            }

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

            wlanWatcher = new WlanNotificationWatcher(() =>
            {
                if (closing || IsDisposed) return;
                try { BeginInvoke(() => _ = HandleResumeOrWlanChangeAsync()); }
                catch { }
            });

            bool wantBoostAuto = settings.AutoOptimizeOnGearUp && latestGearUp.State == GearUpState.Boosting;
            bool wantGameAuto = settings.AutoOptimizeOnGame && latestGearUp.GameRunning;
            if (!orchestrator.IsSessionActive && !orchestrator.HasPendingWifiRecovery &&
                (wantBoostAuto || wantGameAuto) &&
                WifiInfo.IsAdmin &&
                currentWifi != null)
            {
                await RunBusy(() => ToggleOptimization(fromAuto: true));
            }
            else if (latestGearUp.State == GearUpState.ConnectionError)
            {
                notifier?.Notify("gearup_err", "Cảnh báo GearUP / Kết nối", latestGearUp.Detail, ToolTipIcon.Error, 20);
            }

            if (orchestrator.IsSessionActive && (latestGearUp.GameRunning || latestGearUp.State == GearUpState.Boosting))
                sawGameOrBoostInSession = true;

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
                Program.AppendErrorLog(store.Root, ex);
                Close();
            }
        }
    }

    void RefreshState(bool forceNicRead = false)
    {
        if (IsDisposed || closing) return;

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

            if (forceNicRead || cachedNicAdapterId != currentWifi.Id)
            {
                var props = orchestrator.NicTuner.Read(currentWifi.Id);
                cachedNicRecs = WifiAdapterTuner.Recommend(props);
                cachedNicAdapterId = currentWifi.Id;
            }
            int need = cachedNicRecs.Count(x => !x.AlreadyOptimal);
            badgeDriver.Text = cachedNicRecs.Length == 0 ? "Không hỗ trợ" : need == 0 ? $"Đã tối ưu ({cachedNicRecs.Length}/{cachedNicRecs.Length})" : $"Cần chỉnh ({need} mục)";
            badgeDriver.ForeColor = need == 0 && cachedNicRecs.Length > 0 ? Theme.Green : Theme.Amber;
            subDriver.Text = currentWifi.Description;
        }
        else
        {
            currentRadio = null;
            cachedNicAdapterId = null;
            cachedNicRecs = Array.Empty<NicRecommendation>();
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
        badgeBgThrottle.Text = orchestrator.IsThrottlePaused
            ? "Đang tạm tắt"
            : thActive ? $"Giới hạn {settings.ThrottleMbps} Mb/s" : "Tắt";
        badgeBgThrottle.ForeColor = orchestrator.IsThrottlePaused
            ? Theme.Amber
            : thActive ? Theme.Green : Theme.Muted;
        lblBgThrottle.Text = $"Giới hạn tải nền ({settings.ThrottleMbps} Mb/s)";
        subBgThrottle.Text = settings.ThrottleApps;

        bool active = orchestrator.IsSessionActive;
        bool pendingRecovery = orchestrator.HasPendingWifiRecovery;
        heroBtn.Text = active ? "ĐANG TỐI ƯU · BẤM ĐỂ TẮT & KHÔI PHỤC"
            : pendingRecovery ? "THỬ KHÔI PHỤC PHIÊN TRƯỚC" : "BẬT TỐI ƯU WI-FI CHO GAME";
        UpdateTrayAndTaskbarStatus();

        bool canAct = !busy && !closing;
        heroBtn.Enabled = canAct && (currentWifi != null || active || pendingRecovery);
        Theme.StyleButton(heroBtn, active ? Theme.Green : Theme.Accent, Theme.Base);
        restoreAllBtn.Enabled = canAct && (active || pendingRecovery || orchestrator.NicTuner.Backup != null
            || orchestrator.Qos.Current != null || orchestrator.Qos.PendingNla != null);
        channelGuideBtn.Enabled = canAct && currentWifi != null;
        dfsChannelBtn.Enabled = canAct && currentWifi != null;
        driverDetailBtn.Enabled = canAct && cachedNicRecs.Length > 0;
        gearUpActionBtn.Enabled = canAct && currentWifi != null;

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

    void UpdateTrayAndTaskbarStatus()
    {
        bool active = orchestrator.IsSessionActive;
        var st = latestGearUp;

        if (trayToggleItem != null)
            trayToggleItem.Text = active ? "Tắt tối ưu & Khôi phục"
                : orchestrator.HasPendingWifiRecovery ? "Thử khôi phục phiên trước" : "Bật tối ưu Wi-Fi ngay";
        if (trayPauseThrottleItem != null)
        {
            trayPauseThrottleItem.Enabled = active && !busy && !closing;
            trayPauseThrottleItem.Checked = orchestrator.IsThrottlePaused;
        }

        if (!IsTrayHidden || smoke)
        {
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
                    GearUpState.Boosting => st.LocalWifiLag ? Theme.Amber : Theme.Green,
                    GearUpState.ConnectionError => Theme.Rose,
                    GearUpState.Idle => Theme.Accent,
                    _ => Theme.Muted
                };
            }
            gearUpActionBtn.Visible = st?.State == GearUpState.Boosting && !active;
        }

        bool hasError = lastOptHasError || st?.State == GearUpState.ConnectionError || (active && wifiDropAlerted);
        TrayHealth health = hasError ? TrayHealth.WarningError : active ? TrayHealth.ActiveOk : TrayHealth.Idle;
        string tooltip = st?.State == GearUpState.ConnectionError
            ? "Wi-Fi Optimizer · Lỗi GearUP/Mạng"
            : active && st?.LocalWifiLag == true
                ? "Wi-Fi Optimizer · Wi-Fi nội bộ lag"
                : active && st?.State == GearUpState.Boosting
                    ? "Wi-Fi Optimizer · Đang tối ưu + GearUP Boost"
                    : active
                        ? "Wi-Fi Optimizer · Đang tối ưu"
                        : "Wi-Fi Game Optimizer";
        notifier?.SetTrayHealth(health, tooltip);
        UpdateTaskbarOverlay();
    }

    void UpdateTaskbarOverlay()
    {
        if (smoke || IsDisposed || closing || !IsHandleCreated) return;
        bool active = orchestrator.IsSessionActive;
        var st = latestGearUp;
        bool hasError = lastOptHasError || st?.State == GearUpState.ConnectionError || (active && wifiDropAlerted);
        int desired = hasError ? 2 : active ? 1 : 0;
        if (desired == overlayState) return;
        overlayState = desired;

        if (desired == 2)
        {
            dotRedIcon ??= TaskbarIdentity.CreateStatusDotIcon(Theme.Rose);
            TaskbarIdentity.SetOverlayIcon(Handle, dotRedIcon, "Lỗi kết nối hoặc GearUP");
        }
        else if (desired == 1)
        {
            dotGreenIcon ??= TaskbarIdentity.CreateStatusDotIcon(Theme.Green);
            TaskbarIdentity.SetOverlayIcon(Handle, dotGreenIcon, "Đang bật tối ưu Wi-Fi");
        }
        else
        {
            TaskbarIdentity.SetOverlayIcon(Handle, null, string.Empty);
        }
    }

    async Task RunBusy(Func<Task> action)
    {
        if (busy || closing) return;
        busy = true;
        if (!IsTrayHidden) RefreshState();
        else UpdateTrayAndTaskbarStatus();
        try { await action(); }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception ex) { SetStatus("Lỗi: " + ex.Message, StatusTone.Error); }
        finally
        {
            bool forceNic = nextRefreshForceNic;
            nextRefreshForceNic = false;
            busy = false;
            if (!IsTrayHidden) RefreshState(forceNic);
            else UpdateTrayAndTaskbarStatus();
        }
    }

    async Task ToggleOptimization(bool fromAuto = false)
    {
        if (orchestrator.IsSessionActive || orchestrator.HasPendingWifiRecovery)
        {
            if (latestGearUp?.State == GearUpState.Boosting || latestGearUp?.GameRunning == true)
                userDisabledDuringSession = true;
            sawGameOrBoostInSession = false;
            idleSinceUtc = null;
            lastOptHasError = false;
            string msg = await orchestrator.DisableSession(p => SetStatus(p, StatusTone.Neutral));
            ShowRestoreResult("opt_off", "Đã tắt tối ưu Wi-Fi", msg);
            return;
        }

        currentWifi ??= WifiInfo.FindWifi();
        if (currentWifi == null) throw new InvalidOperationException("Chưa thấy kết nối Wi-Fi.");
        if (!WifiInfo.IsAdmin) throw new InvalidOperationException("Hãy bấm 'Nâng quyền' ở góc trên để chạy với quyền Quản trị.");

        userDisabledDuringSession = false;
        sawGameOrBoostInSession = latestGearUp?.State == GearUpState.Boosting || latestGearUp?.GameRunning == true;
        idleSinceUtc = null;
        PersistMainSettings();

        bool allowAdapterRestart = !fromAuto &&
            latestGearUp?.State != GearUpState.Boosting &&
            latestGearUp?.GameRunning != true;
        nextRefreshForceNic = allowAdapterRestart;

        var result = await orchestrator.EnableAll(
            currentWifi,
            settings,
            p => SetStatus(p, StatusTone.Neutral),
            allowAdapterRestart: allowAdapterRestart);

        lastOptHasError = result.HasErrors;
        SetStatus(result.Summary, result.HasErrors ? StatusTone.Error : StatusTone.Success);
        if (result.HasErrors)
        {
            notifier?.Notify("opt_err", "Lỗi tối ưu mạng", result.Summary, ToolTipIcon.Error, 15);
        }
        else if (fromAuto)
        {
            string title = latestGearUp?.State == GearUpState.Boosting
                ? "GearUP đang Boost — đã tự tối ưu Wi-Fi!"
                : "Đã phát hiện Game — tự tối ưu Wi-Fi!";
            notifier?.Notify("opt_auto", title, result.Summary, ToolTipIcon.Info, 15);
        }
        else
        {
            notifier?.Notify("opt_ok", "Đã tối ưu mạng xong", result.Summary, ToolTipIcon.Info, 15);
        }
    }

    async Task AutoDisableSessionAsync(int delaySec)
    {
        if (!orchestrator.IsSessionActive) return;
        lastOptHasError = false;
        string msg = await orchestrator.DisableSession(p => SetStatus(p, StatusTone.Neutral));
        ShowRestoreResult("auto_off", "Đã tự tắt tối ưu Wi-Fi",
            $"Game & GearUP đã dừng {delaySec}s. " + msg);
    }

    async Task ConfirmAndRestoreAll()
    {
        modalDepth++;
        DialogResult answer;
        try
        {
            answer = MessageBox.Show(this,
                "Khôi phục toàn bộ Driver Wi-Fi, DSCP QoS, Power Plan và WLAN về mặc định ban đầu?",
                "Khôi phục mặc định", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        }
        finally { modalDepth--; }

        if (answer != DialogResult.Yes) return;
        if (!WifiInfo.IsAdmin && (orchestrator.NicTuner.Backup != null || orchestrator.Qos.Current != null
            || orchestrator.Qos.PendingNla != null || orchestrator.Throttle.Current != null))
            throw new InvalidOperationException("Cần quyền Quản trị để gỡ Driver/QoS. Hãy bấm 'Nâng quyền' ở góc trên.");

        if (latestGearUp?.State == GearUpState.Boosting || latestGearUp?.GameRunning == true)
            userDisabledDuringSession = true;
        sawGameOrBoostInSession = false;
        idleSinceUtc = null;
        lastOptHasError = false;
        nextRefreshForceNic = true;

        string msg = await orchestrator.RestoreAllDefaults(p => SetStatus(p, StatusTone.Neutral));
        ShowRestoreResult("opt_restore", "Đã khôi phục tất cả mặc định", msg);
    }

    void ShowRestoreResult(string key, string successTitle, string message)
    {
        lastOptHasError = orchestrator.HasPendingWifiRecovery;
        SetStatus(message, lastOptHasError ? StatusTone.Error : StatusTone.Neutral);
        notifier?.Notify(key, lastOptHasError ? "Còn thiết lập Wi-Fi cần khôi phục" : successTitle,
            message, lastOptHasError ? ToolTipIcon.Error : ToolTipIcon.Info, 10);
    }

    async Task PollMonitorTick(bool forceRefresh = false)
    {
        if (polling || closing) return;
        polling = true;
        try
        {
            var prev = latestGearUp;
            bool needPingNow = forceRefresh ||
                prev?.State == GearUpState.Boosting ||
                prev?.GameRunning == true ||
                (pingPaceCounter++ % 4 == 0);

            var st = await Task.Run(() => gearUpMonitor.Poll(settings.GameExecutable, needPingNow), shutdown.Token);
            if (closing || IsDisposed) return;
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
                    if (orchestrator.IsSessionActive)
                    {
                        notifier?.Notify("combo_ok", "Combo tối ưu sẵn sàng",
                            "Wi-Fi đã tối ưu + GearUP đang Boost ổn định.", ToolTipIcon.Info, 20);
                    }
                    else if (!settings.AutoOptimizeOnGearUp && !userDisabledDuringSession && modalDepth == 0)
                    {
                        notifier?.Notify("gearup_remind", "GearUP đang bật Boost",
                            "Bấm vào đây để bật tối ưu Wi-Fi ngay!", ToolTipIcon.Info, 30,
                            () => BeginInvoke(() => _ = RunBusy(() => ToggleOptimization(false))));
                    }
                }
            }
            else if ((st.State == GearUpState.Idle || st.State == GearUpState.NotRunning) && prev?.State == GearUpState.Boosting)
            {
                if (st.State == GearUpState.Idle)
                {
                    notifier?.Notify("gearup_stop", "GearUP đã dừng Boost",
                        "Phiên Boost của GearUP vừa kết thúc.", ToolTipIcon.Info, 15);
                }
            }

            if (st.LocalWifiLag && st.StateChanged)
            {
                SetStatus(st.Detail, StatusTone.Neutral);
                notifier?.Notify("wifi_lag", "Wi-Fi nội bộ lag", st.Detail, ToolTipIcon.Warning, 30);
            }

            // Clear userDisabledDuringSession only when BOTH Game and GearUP Boost have stopped.
            if (!st.GameRunning && st.State != GearUpState.Boosting)
                userDisabledDuringSession = false;

            if (modalDepth == 0 && !busy && !closing)
            {
                currentWifi ??= WifiInfo.FindWifi();
                bool triggerBoost = settings.AutoOptimizeOnGearUp && st.State == GearUpState.Boosting;
                bool triggerGame = settings.AutoOptimizeOnGame && st.GameRunning;

                if (!orchestrator.IsSessionActive && !orchestrator.HasPendingWifiRecovery && !userDisabledDuringSession && (triggerBoost || triggerGame))
                {
                    if (WifiInfo.IsAdmin && currentWifi != null)
                    {
                        await RunBusy(() => ToggleOptimization(fromAuto: true));
                    }
                    else if (triggerBoost && prev?.State != GearUpState.Boosting)
                    {
                        notifier?.Notify("gearup_remind", "GearUP đang bật Boost",
                            "Bấm vào đây để bật tối ưu Wi-Fi ngay!", ToolTipIcon.Info, 30,
                            () => BeginInvoke(() => _ = RunBusy(() => ToggleOptimization(false))));
                    }
                }
                else if (orchestrator.IsSessionActive)
                {
                    // Hold Wi-Fi power = Max Perf / PCIe ASPM = Off for the whole session, even if another app
                    // (1-Click Gaming Optimizer, Windows, a vendor tool) changes them or switches power plan mid-game.
                    if (orchestrator.GameMode.Pending?.Active == true)
                    {
                        var guardWifi = currentWifi;
                        string? guardNote = await Task.Run(() => orchestrator.GameMode.EnsureApplied(guardWifi));
                        if (!string.IsNullOrEmpty(guardNote))
                            SetStatus(guardNote, StatusTone.Neutral);
                    }

                    if (st.GameRunning || st.State == GearUpState.Boosting)
                    {
                        sawGameOrBoostInSession = true;
                        idleSinceUtc = null;
                    }
                    else if (settings.AutoOffWhenIdle && sawGameOrBoostInSession)
                    {
                        idleSinceUtc ??= DateTimeOffset.UtcNow;
                        int delay = Math.Clamp(settings.AutoOffDelaySeconds, 15, 300);
                        if ((DateTimeOffset.UtcNow - idleSinceUtc.Value).TotalSeconds >= delay)
                        {
                            sawGameOrBoostInSession = false;
                            idleSinceUtc = null;
                            await RunBusy(() => AutoDisableSessionAsync(delay));
                        }
                    }
                }
                else
                {
                    sawGameOrBoostInSession = false;
                    idleSinceUtc = null;
                }
            }

            if (forceRefresh || (!IsTrayHidden && !busy))
                RefreshState(forceNicRead: false);
            else
                UpdateTrayAndTaskbarStatus();
        }
        catch (OperationCanceledException) { }
        catch { }
        finally { polling = false; }
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume || closing || IsDisposed) return;
        try { BeginInvoke(() => _ = HandleResumeOrWlanChangeAsync()); }
        catch { }
    }

    async Task HandleResumeOrWlanChangeAsync()
    {
        if (closing || IsDisposed) return;
        try
        {
            var wifi = await Task.Run(WifiInfo.FindWifi);
            if (closing || IsDisposed) return;
            currentWifi = wifi;

            if (orchestrator.IsSessionActive && wifi != null)
            {
                string? note = await Task.Run(() => orchestrator.GameMode.EnsureApplied(wifi));
                if (!string.IsNullOrEmpty(note))
                    SetStatus(note, StatusTone.Neutral);
            }

            if (!IsTrayHidden) RefreshState(forceNicRead: false);
            else UpdateTrayAndTaskbarStatus();
        }
        catch { }
    }

    void OpenSettingsDialog()
    {
        using var dlg = new Form
        {
            Text = "Cài đặt · Wi-Fi Game Optimizer",
            Size = new(495, 425),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Base,
            ForeColor = Theme.Ink,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            Font = Theme.Font(9.5f),
            Padding = new(16)
        };
        dlg.HandleCreated += (_, _) => Theme.ApplyDarkTitleBar(dlg.Handle);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 10, BackColor = Theme.Base
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));

        var notifyRow = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
            Margin = new(0, 0, 0, 8), BackColor = Theme.Base
        };
        var lblNotify = Theme.Label("Chế độ thông báo:", 9.5f, true);
        lblNotify.Margin = new(0, 4, 8, 0);
        var notifyCombo = new ComboBox
        {
            Width = 200, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Side,
            ForeColor = Theme.Ink, Font = Theme.Font(9.5f), FlatStyle = FlatStyle.Flat
        };
        notifyCombo.Items.AddRange(new object[] { "Tất cả", "Chỉ lỗi / cảnh báo", "Tắt hoàn toàn" });
        notifyCombo.SelectedIndex = settings.NotifyMode switch
        {
            NotificationMode.ErrorsOnly => 1,
            NotificationMode.Off => 2,
            _ => 0
        };
        notifyRow.Controls.Add(lblNotify);
        notifyRow.Controls.Add(notifyCombo);
        layout.Controls.Add(notifyRow);

        CheckBox MakeOpt(string label, bool val) => new()
        {
            Text = label, Checked = val, AutoSize = true, ForeColor = Theme.Ink,
            Font = Theme.Font(9.5f), UseMnemonic = false, Cursor = Cursors.Hand, Margin = new(0, 0, 0, 8)
        };

        var cFullscreenSound = MakeOpt("Phát âm báo nhẹ khi đang chơi Fullscreen (không pop-up)", settings.SoundAlertInFullscreen);
        var cAutoGame = MakeOpt("Tự bật tối ưu khi phát hiện Game đang chạy", settings.AutoOptimizeOnGame);
        var cAutoBoost = MakeOpt("Tự bật tối ưu khi GearUP bắt đầu Boost (không restart card)", settings.AutoOptimizeOnGearUp);
        var cDscpGearUp = MakeOpt("Ưu tiên DSCP 46 cho cả gearup_booster.exe", settings.AutoDscpGearUp);
        var cBlockDownloads = MakeOpt("Chặn tải nền Windows trong phiên chơi (Metered + BITS)", settings.BlockBackgroundDownloadsInSession);

        var autoOffRow = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
            Margin = new(0, 0, 0, 8), BackColor = Theme.Base
        };
        var cAutoOff = MakeOpt("Tự tắt tối ưu khi Game & GearUP dừng sau:", settings.AutoOffWhenIdle);
        cAutoOff.Margin = new(0, 3, 6, 0);
        var numDelay = new NumericUpDown
        {
            Minimum = 15, Maximum = 300,
            Value = Math.Clamp(settings.AutoOffDelaySeconds, 15, 300),
            Width = 62, BackColor = Theme.Side, ForeColor = Theme.Ink,
            Font = Theme.Font(9.5f), BorderStyle = BorderStyle.FixedSingle,
            Margin = new(0, 0, 4, 0)
        };
        var lblSec = Theme.Label("giây", 9.5f, false, Theme.Muted);
        lblSec.Margin = new(0, 4, 0, 0);
        autoOffRow.Controls.AddRange(new Control[] { cAutoOff, numDelay, lblSec });

        var cTrayAlways = MakeOpt("Bấm nút X luôn thu nhỏ xuống khay hệ thống", settings.MinimizeToTrayAlways);
        bool actualStartup = StartupTaskHelper.IsStartupTaskEnabled();
        var cStartWindows = MakeOpt("Khởi động cùng Windows vào khay (--tray, 0 UAC)", actualStartup || settings.StartWithWindows);

        layout.Controls.Add(cFullscreenSound);
        layout.Controls.Add(cAutoGame);
        layout.Controls.Add(cAutoBoost);
        layout.Controls.Add(cDscpGearUp);
        layout.Controls.Add(cBlockDownloads);
        layout.Controls.Add(autoOffRow);
        layout.Controls.Add(cTrayAlways);
        layout.Controls.Add(cStartWindows);

        var save = Theme.Button("Lưu", true);
        var cancel = Theme.Button("Hủy");
        save.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        var btns = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Margin = new(0, 8, 0, 0) };
        btns.Controls.AddRange(new Control[] { cancel, save });

        dlg.Controls.Add(layout);
        dlg.Controls.Add(btns);
        dlg.AcceptButton = save;
        dlg.CancelButton = cancel;

        modalDepth++;
        DialogResult result;
        try { result = dlg.ShowDialog(this); }
        finally { modalDepth--; }

        if (result != DialogResult.OK) return;

        bool startWin = cStartWindows.Checked;
        if (startWin != actualStartup)
        {
            var (ok, err) = StartupTaskHelper.SetStartupTask(startWin, ResolveExePath());
            if (!ok)
            {
                MessageBox.Show(this,
                    $"Không thể {(startWin ? "bật" : "tắt")} khởi động cùng Windows:\n{err}\n\nHãy bấm 'Nâng quyền' (Run as Administrator) rồi thử lại.",
                    "Khởi động cùng Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                startWin = actualStartup;
            }
        }

        var nextMode = notifyCombo.SelectedIndex switch
        {
            1 => NotificationMode.ErrorsOnly,
            2 => NotificationMode.Off,
            _ => NotificationMode.All
        };

        settings = settings with
        {
            NotifyMode = nextMode,
            EnableNotifications = nextMode != NotificationMode.Off,
            SoundAlertInFullscreen = cFullscreenSound.Checked,
            AutoOptimizeOnGame = cAutoGame.Checked,
            AutoOptimizeOnGearUp = cAutoBoost.Checked,
            AutoDscpGearUp = cDscpGearUp.Checked,
            BlockBackgroundDownloadsInSession = cBlockDownloads.Checked,
            AutoOffWhenIdle = cAutoOff.Checked,
            AutoOffDelaySeconds = (int)numDelay.Value,
            MinimizeToTrayAlways = cTrayAlways.Checked,
            StartWithWindows = startWin
        };
        store.SaveSettings(settings);
        RefreshState();
    }

    void ShowBrowseExeMenu()
    {
        browseMenu.Items.Clear();

        var runningMenu = new ToolStripMenuItem("Chọn từ cửa sổ đang chạy");
        int selfPid = Environment.ProcessId;
        var seenExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(string Label, string Exe)>();

        Process[] procs = Array.Empty<Process>();
        try
        {
            procs = Process.GetProcesses();
            foreach (var p in procs)
            {
                try
                {
                    if (p.Id == selfPid || p.MainWindowHandle == IntPtr.Zero) continue;
                    string title = p.MainWindowTitle;
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    string exeName = p.ProcessName + ".exe";
                    try
                    {
                        string? mod = p.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(mod)) exeName = Path.GetFileName(mod);
                    }
                    catch { }
                    if (seenExes.Add(exeName))
                    {
                        string shortTitle = title.Length > 34 ? title[..34] + "…" : title;
                        entries.Add(($"{shortTitle} ({exeName})", exeName));
                    }
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            foreach (var p in procs) { try { p.Dispose(); } catch { } }
        }

        if (entries.Count == 0)
        {
            runningMenu.DropDownItems.Add(new ToolStripMenuItem("Không có cửa sổ game nào") { Enabled = false });
        }
        else
        {
            foreach (var (label, exe) in entries.OrderBy(e => e.Label, StringComparer.OrdinalIgnoreCase))
            {
                string capturedExe = exe;
                runningMenu.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) => AddGameExecutable(capturedExe)));
            }
        }

        var fileItem = new ToolStripMenuItem("Chọn file .exe…", null, (_, _) => PickGameExeFromDialog());
        browseMenu.Items.Add(runningMenu);
        browseMenu.Items.Add(fileItem);
        browseMenu.Show(browseExeBtn, new Point(0, browseExeBtn.Height));
    }

    void AddGameExecutable(string exeName)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return;
        var list = OptimizerSettings.ParseGameExecutables(exeBox.Text).ToList();
        if (!list.Any(x => x.Equals(exeName, StringComparison.OrdinalIgnoreCase)))
            list.Add(exeName);
        exeBox.Text = string.Join(", ", list);
        PersistMainSettings();
        RefreshState();
    }

    void PickGameExeFromDialog()
    {
        using var dlg = new System.Windows.Forms.OpenFileDialog { Filter = "Game Executable (*.exe)|*.exe", Title = "Chọn tệp .exe của game" };
        modalDepth++;
        DialogResult res;
        try { res = dlg.ShowDialog(this); }
        finally { modalDepth--; }

        if (res == DialogResult.OK)
            AddGameExecutable(Path.GetFileName(dlg.FileName));
    }

    void EditBgApps()
    {
        using var dlg = new Form
        {
            Text = "Ứng dụng nền cần giới hạn", Size = new(460, 235), StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Base, ForeColor = Theme.Ink, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, Font = Theme.Font(9.5f), Padding = new(16)
        };
        dlg.HandleCreated += (_, _) => Theme.ApplyDarkTitleBar(dlg.Handle);

        var apps = Theme.Text(settings.ThrottleApps, 410);
        var mbps = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 500,
            Value = Math.Clamp(settings.ThrottleMbps, 1, 500),
            Width = 100,
            BackColor = Theme.Side,
            ForeColor = Theme.Ink,
            Font = Theme.Font(9.5f),
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new(0, 2, 0, 8)
        };
        var save = Theme.Button("Lưu", true);
        var cancel = Theme.Button("Hủy");
        save.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;

        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        layout.Controls.Add(Theme.Label("Danh sách tệp .exe (cách nhau bằng dấu phẩy):", 9, true));
        layout.Controls.Add(apps);
        layout.Controls.Add(Theme.Label("Giới hạn tối đa mỗi app (Mb/s, từ 1 đến 500):", 9, true));
        layout.Controls.Add(mbps);
        var btns = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        btns.Controls.AddRange(new Control[] { save, cancel });
        layout.Controls.Add(btns);
        dlg.Controls.Add(layout);
        dlg.AcceptButton = save;
        dlg.CancelButton = cancel;

        modalDepth++;
        DialogResult res;
        try { res = dlg.ShowDialog(this); }
        finally { modalDepth--; }

        if (res == DialogResult.OK)
        {
            settings = settings with { ThrottleApps = apps.Text.Trim(), ThrottleMbps = (int)mbps.Value };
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
        dlg.HandleCreated += (_, _) => Theme.ApplyDarkTitleBar(dlg.Handle);

        var grid = Theme.Grid(("Thông số", 150), ("Hiện tại", 105), ("Đề xuất", 105), ("Trạng thái", 90), ("Lý do", 210));
        foreach (var r in cachedNicRecs)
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
                RefreshState(forceNicRead: true);
            }
            catch (Exception ex) { SetStatus("Lỗi: " + ex.Message, StatusTone.Error); restoreBtn.Enabled = true; }
        };
        var closeBtn = Theme.Button("Đóng");
        closeBtn.Click += (_, _) => dlg.Close();
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        bar.Controls.AddRange(new Control[] { closeBtn, restoreBtn });
        dlg.Controls.Add(grid);
        dlg.Controls.Add(bar);

        modalDepth++;
        try { dlg.ShowDialog(this); }
        finally { modalDepth--; }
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
        dlg.HandleCreated += (_, _) => Theme.ApplyDarkTitleBar(dlg.Handle);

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

        modalDepth++;
        try { dlg.ShowDialog(this); }
        finally { modalDepth--; }
    }

    void SetStatus(string text, StatusTone tone)
    {
        if (IsDisposed || closing) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => SetStatus(text, tone)); }
            catch { }
            return;
        }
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
            string exe = ResolveExePath();
            forceExit = true;
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = "--relaunch"
            });
            Close();
        }
        catch (Exception ex)
        {
            forceExit = false;
            SetStatus("Không nâng quyền được: " + ex.Message, StatusTone.Error);
        }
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

    void BuildTray()
    {
        if (smoke)
        {
            notifier = new NotificationService(null, Icon, () => NotificationMode.Off, () => false);
            return;
        }

        trayMenu = new ContextMenuStrip();
        Theme.ApplyDarkMenu(trayMenu);

        var openItem = new ToolStripMenuItem("Mở cửa sổ", null, (_, _) => ShowFromTray());
        trayToggleItem = new ToolStripMenuItem("Bật tối ưu Wi-Fi ngay", null, async (_, _) =>
        {
            await RunBusy(() => ToggleOptimization(false));
        });
        trayPauseThrottleItem = new ToolStripMenuItem("Tạm tắt giới hạn tải nền", null, async (_, _) =>
        {
            if (!orchestrator.IsSessionActive) return;
            await RunBusy(async () =>
            {
                string? msg = await orchestrator.SetThrottlePaused(!orchestrator.IsThrottlePaused, settings, currentWifi);
                if (!string.IsNullOrEmpty(msg))
                    SetStatus(msg, StatusTone.Neutral);
            });
        })
        { Enabled = false };
        var exitItem = new ToolStripMenuItem("Thoát & Khôi phục gốc", null, (_, _) => ExitAndRestore());

        trayMenu.Items.AddRange(new ToolStripItem[]
        {
            openItem,
            trayToggleItem,
            trayPauseThrottleItem,
            new ToolStripSeparator(),
            exitItem
        });

        trayIcon = new NotifyIcon
        {
            Icon = Icon ?? SystemIcons.Application,
            Text = "Wi-Fi Game Optimizer",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        trayIcon.DoubleClick += (_, _) => ShowFromTray();
        notifier = new NotificationService(
            trayIcon,
            Icon,
            () => settings.NotifyMode,
            () => settings.SoundAlertInFullscreen,
            defaultOnClick: ShowFromTray);
    }

    public void ShowFromTray()
    {
        if (IsDisposed || closing) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(ShowFromTray); }
            catch { }
            return;
        }
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        TopMost = true;
        TopMost = false;
        RefreshState(forceNicRead: false);
    }

    public void RequestGracefulExit()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(RequestGracefulExit); }
            catch { }
            return;
        }
        forceExit = true;
        Close();
    }

    void ExitAndRestore()
    {
        forceExit = true;
        Close();
    }

    void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        forceExit = true;
        try { orchestrator.GameMode.Disable(); } catch { }
        try { orchestrator.Throttle.RestoreMeteredSync(); } catch { }
    }

    void CleanupTransientSync()
    {
        if (!orchestrator.IsSessionActive && !orchestrator.HasPendingWifiRecovery) return;
        try
        {
            Task.Run(() => orchestrator.DisableSession(null)).Wait(TimeSpan.FromSeconds(8));
        }
        catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;

        bool shouldMinimize = settings.MinimizeToTrayAlways ||
            (settings.MinimizeToTrayWhenActive && orchestrator.IsSessionActive);
        if (!smoke && !forceExit && e.CloseReason == CloseReason.UserClosing && shouldMinimize)
        {
            e.Cancel = true;
            Hide();
            if (!trayTipShown)
            {
                trayTipShown = true;
                notifier?.Notify("tray_minimized", "Wi-Fi Game Optimizer",
                    "Ứng dụng đang chạy nền ở khay hệ thống để theo dõi Game & tối ưu Wi-Fi.", ToolTipIcon.Info, 60);
            }
            return;
        }

        closing = true;
        monitorTimer?.Stop();
        wlanWatcher?.Dispose();
        wlanWatcher = null;
        shutdown.Cancel();
        CleanupTransientSync();
        DisposeTrayAndNotifier();
    }

    void DisposeTrayAndNotifier()
    {
        if (trayIcon != null)
        {
            try { trayIcon.Visible = false; } catch { }
            try { trayIcon.Icon = null; } catch { }
            try { trayIcon.Dispose(); } catch { }
            trayIcon = null;
        }
        notifier?.Dispose();
        notifier = null;
        trayMenu?.Dispose();
        trayMenu = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (Program.RequestGracefulExitAction == RequestGracefulExit)
                Program.RequestGracefulExitAction = null;
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            monitorTimer?.Stop();
            monitorTimer?.Dispose();
            monitorTimer = null;
            wlanWatcher?.Dispose();
            wlanWatcher = null;
            DisposeTrayAndNotifier();
            browseMenu.Dispose();
            toolTip.Dispose();
            dotGreenIcon?.Dispose();
            dotGreenIcon = null;
            dotRedIcon?.Dispose();
            dotRedIcon = null;
            shutdown.Dispose();
        }
        base.Dispose(disposing);
    }
}
