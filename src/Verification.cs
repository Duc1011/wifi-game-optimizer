using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WiFiGameOptimizer;

static class Verification
{
    public static async Task<int> Run(bool live, string root)
    {
        Directory.CreateDirectory(root);
        using var report = new StreamWriter(Path.Combine(root, "verification.txt"));
        try
        {
            if (live)
            {
                var wifi = WifiInfo.FindWifi() ?? throw new InvalidOperationException("Không thấy adapter Wi-Fi đang kết nối.");
                var radio = WifiInfo.ReadRadio(wifi, includeAp: true);
                report.WriteLine($"Wi-Fi: {wifi.Name} ({wifi.Description}) IF {wifi.Index} | {radio.Band} ch={radio.Channel} dfs={radio.IsDfs} rssi={radio.Rssi} link={radio.TxMbps}/{radio.RxMbps} phy={radio.PhyType}");
                Need(string.IsNullOrEmpty(wifi.Gateway) || WifiInfo.PingGateway(wifi.Address, wifi.Gateway), "Ping Gateway thành công qua Wi-Fi.");
                var store = new StateStore(root);
                var gm = new WifiGameMode(store, new WindowsWifiRuntimeBackend()).ReadStatus(wifi);
                report.WriteLine($"Runtime: {gm.Summary}");
                var nicProps = new WindowsNicPropertyBackend().ReadProperties(wifi.Id);
                var recs = WifiAdapterTuner.Recommend(nicProps);
                report.WriteLine($"Driver props={nicProps.Length}, tunable={recs.Count(r => !r.AlreadyOptimal)}");
                var scan = await WifiChannelAdvisor.Scan(wifi, false, default);
                report.WriteLine($"Channels: {scan.Networks.Length} AP(s) | {scan.Recommendation}");
                var guProbe = new WindowsGearUpProbe();
                var guSnap = guProbe.Probe("wwm.exe");
                var guSt = new GearUpMonitor(guProbe).Evaluate(guSnap);
                report.WriteLine($"GearUP: state={guSt.State} text='{guSt.ShortText}' proc={guSnap.ProcessRunning} drv={guSnap.DriverRunning} relayTcp={guSnap.RelayTcpEstablished} localProxy={guSnap.LocalProxyEstablished} udp={guSnap.UdpRelayEndpoints}");
                report.WriteLine("PASS: Windows live read-only");
                return 0;
            }

            var storePath = Path.Combine(root, "unit-" + Guid.NewGuid().ToString("N"));
            var storeUnit = new StateStore(storePath);
            var wifiMock = new WifiAdapter(Guid.NewGuid(), "Wi-Fi", "Realtek RTL8852BE", 12, "192.168.1.50", "192.168.1.1", 1201);

            // 1. StateStore settings round-trip + zero .jsonl files.
            var defaultSettings = storeUnit.LoadSettings();
            storeUnit.SaveSettings(defaultSettings with { GameExecutable = "valorant.exe" });
            Need(storeUnit.LoadSettings().GameExecutable == "valorant.exe", "StateStore lưu và đọc lại cấu hình đúng.");

            // 2. WifiGameMode persistent handle + rollback + crash recovery.
            var fakeGm = new FakeWifiRuntimeBackend(wifiMock.Id) { BackgroundScan = true, MediaStreaming = false, AcPower = 2, DcPower = 3 };
            var gmUnit = new WifiGameMode(storeUnit, fakeGm);
            gmUnit.Enable(wifiMock);
            Need(fakeGm.BackgroundScan == false && fakeGm.MediaStreaming == true && fakeGm.AcPower == 0 && fakeGm.DcPower == 0 && fakeGm.HandleOpen,
                "WifiGameMode tắt quét nền, bật Media Streaming, giữ handle mở và đặt Power Max Perf.");
            gmUnit.Disable();
            Need(fakeGm.BackgroundScan == true && fakeGm.MediaStreaming == false && fakeGm.AcPower == 2 && fakeGm.DcPower == 3 && !fakeGm.HandleOpen && gmUnit.Pending == null,
                "WifiGameMode khôi phục nguyên trạng và đóng WLAN handle khi tắt.");

            var failGm = new FakeWifiRuntimeBackend(wifiMock.Id) { BackgroundScan = true, MediaStreaming = false, AcPower = 2, DcPower = 2, FailPowerVerify = true };
            var gmFail = new WifiGameMode(storeUnit, failGm);
            try { gmFail.Enable(wifiMock); throw new Exception("Expected GameMode rollback"); }
            catch (InvalidOperationException)
            {
                Need(failGm.BackgroundScan == true && !failGm.HandleOpen && gmFail.Pending == null,
                    "WifiGameMode tự rollback khi xác minh Power Plan thất bại.");
            }

            // 3. WifiAdapterTuner (Realtek + Intel + Gateway rollback).
            var rtlProps = new[]
            {
                new NicProperty("LpsEn", "Leisure Power Save", "2", "Auto", new() { ["0"] = "Low", ["2"] = "Auto" }),
                new NicProperty("PreferBand", "Preferred Band", "2", "3. 5G first", new() { ["1"] = "2.4G", ["2"] = "3. 5G first" }),
                new NicProperty("RegRoamLevel", "Roaming Aggressiveness", "3", "4. Medium", new() { ["1"] = "2. Lowest", ["3"] = "4. Medium" }),
                new NicProperty("MCCSup", "Multi-Channel Concurrent", "1", "Enabled", new() { ["0"] = "Disabled", ["1"] = "Enabled" })
            };
            var intelProps = new[]
            {
                new NicProperty("RoamingPreferredBandType", "Preferred Band", "0", "No Preference", new() { ["0"] = "No Preference", ["2"] = "Prefer 5GHz" }),
                new NicProperty("RoamAggressiveness", "Roaming Aggressiveness", "3", "Medium", new() { ["1"] = "Lowest", ["3"] = "Medium" }),
                new NicProperty("MIMOPowerSaveMode", "MIMO Power Save Mode", "0", "Auto SMPS", new() { ["0"] = "Auto SMPS", ["2"] = "No SMPS" }),
                new NicProperty("*PacketCoalescing", "Packet Coalescing", "1", "Enabled", new() { ["0"] = "Disabled", ["1"] = "Enabled" })
            };
            Need(WifiAdapterTuner.Recommend(rtlProps).Count(r => !r.AlreadyOptimal) == 3 &&
                WifiAdapterTuner.Recommend(intelProps).Count(r => !r.AlreadyOptimal) == 4,
                "Đề xuất đúng thông số cho Realtek RTL8852BE và Intel Wi-Fi.");

            var fakeNicFail = new FakeNicBackend(wifiMock.Id, rtlProps) { GatewayReachable = false };
            var nicFail = new WifiAdapterTuner(new StateStore(Path.Combine(storePath, "nicfail")), fakeNicFail);
            try { await nicFail.Apply(wifiMock, WifiAdapterTuner.Recommend(rtlProps)); throw new Exception("Expected NIC rollback"); }
            catch (InvalidOperationException ex)
            {
                Need(ex.Message.Contains("hoàn tác") && fakeNicFail.Props["LpsEn"] == "2" && nicFail.Backup == null,
                    "Tự hoàn tác Driver Wi-Fi khi mất Gateway.");
            }

            // 4. OptimizerOrchestrator 1-click lifecycle (EnableAll -> skip optimal driver -> DisableSession -> RestoreAllDefaults -> Crash recovery).
            var orchStore = new StateStore(Path.Combine(storePath, "orch"));
            var fakeNic = new FakeNicBackend(wifiMock.Id, rtlProps) { GatewayReachable = true };
            var fakeQos = new FakeGameQosBackend();
            var fakeBg = new FakeBgThrottleBackend();
            var fakeRt = new FakeWifiRuntimeBackend(wifiMock.Id) { BackgroundScan = true, MediaStreaming = false, AcPower = 2, DcPower = 2 };
            var orch = new OptimizerOrchestrator(orchStore, fakeRt, fakeNic, fakeQos, fakeBg);
            var settings = new OptimizerSettings();

            var r1 = await orch.EnableAll(wifiMock, settings);
            Need(!r1.HasErrors && orch.IsSessionActive && fakeRt.HandleOpen && fakeNic.Props["LpsEn"] == "0" &&
                fakeQos.Policies["WFR_Game_wwmexe"] == ("ActiveStore", 46) &&
                fakeQos.Policies["WFR_Game_gearupboosterexe"] == ("ActiveStore", 46) &&
                fakeQos.Policies.Count == 2 && fakeQos.NlaValue == "1" &&
                qosStateStorePolicyStore(orchStore) == "ActiveStore" &&
                orch.Qos.Current?.ExtraPolicyNames?.Length == 1 &&
                fakeBg.Policies.Count == 7 && fakeBg.CreateBatchCount == 1,
                "Orchestrator bật trọn bộ 1 chạm (ActiveStore QoS game + GearUP + batch 7 app nền).");

            await orch.DisableSession();
            Need(!orch.IsSessionActive && !fakeRt.HandleOpen && fakeRt.BackgroundScan == true && fakeBg.Policies.Count == 0 &&
                fakeBg.RemoveBatchCount == 1 && fakeNic.Props["LpsEn"] == "0" && fakeQos.Policies.Count == 2,
                "DisableSession hoàn nguyên Game Mode + giới hạn nền 1 batch nhưng giữ Driver + DSCP.");

            fakeNic.WriteCount = 0;
            var r2 = await orch.EnableAll(wifiMock, settings);
            Need(!r2.HasErrors && fakeNic.WriteCount == 0 && orch.IsSessionActive &&
                fakeQos.Policies["WFR_Game_wwmexe"] == ("ActiveStore", 46) &&
                fakeQos.Policies["WFR_Game_gearupboosterexe"] == ("ActiveStore", 46),
                "EnableAll lần 2 bỏ qua ghi lại Driver khi đã tối ưu sẵn và giữ ActiveStore DSCP.");

            // Reboot simulation for ActiveStore QoS: policy vanished from memory, SyncActiveState restores NLA and clears backup.
            fakeQos.Policies.Clear();
            bool clearedAfterReboot = await orch.Qos.SyncActiveState();
            Need(clearedAfterReboot && orch.Qos.Current == null && fakeQos.NlaValue == null,
                "SyncActiveState tự khôi phục NLA và xóa trạng thái ActiveStore QoS sau khi khởi động lại Windows.");

            // Re-apply DSCP then RestoreAllDefaults.
            await orch.EnableAll(wifiMock, settings with { AutoDriver = false });
            await orch.RestoreAllDefaults();
            Need(!orch.IsSessionActive && !fakeRt.HandleOpen && fakeBg.Policies.Count == 0 &&
                fakeQos.Policies.Count == 0 && fakeQos.NlaValue == null && fakeNic.Props["LpsEn"] == "2",
                "RestoreAllDefaults hoàn nguyên 100% Driver + DSCP (Game & GearUP) + Game Mode + Giới hạn nền.");

            // Resilience check: isolated QoS failure must not block GameMode or BackgroundThrottle.
            fakeQos.ThrowOnCreate = true;
            var rErr = await orch.EnableAll(wifiMock, settings with { AutoDriver = false });
            Need(rErr.HasErrors && rErr.Summary.Contains("Lỗi:") && orch.IsSessionActive &&
                fakeRt.HandleOpen && fakeBg.Policies.Count == 7 && orch.Qos.Current == null,
                "Orchestrator cô lập lỗi DSCP để Game Mode và Giới hạn nền vẫn hoạt động.");
            fakeQos.ThrowOnCreate = false;
            await orch.DisableSession();

            // Crash recovery check.
            await orch.EnableAll(wifiMock, settings with { AutoDriver = false, AutoDscp = false });
            var recovered = await new OptimizerOrchestrator(new StateStore(orchStore.Root), fakeRt, fakeNic, fakeQos, fakeBg).RecoverCrashBackups();
            Need(recovered != null && !fakeRt.HandleOpen && fakeRt.BackgroundScan == true && fakeBg.Policies.Count == 0,
                "Khôi phục tự động toàn bộ trạng thái tạm khi mở lại sau sự cố.");

            // Theme StyledButton state across Enabled transitions.
            using (var btn = Theme.Button("Test", true))
            {
                Theme.StyleButton(btn, Theme.Green, Theme.Base);
                btn.Enabled = false;
                btn.Enabled = true;
                Need(btn.BackColor == Theme.Green && btn.ForeColor == Theme.Base,
                    "StyledButton giữ nguyên màu xanh lá (Theme.Green) sau khi bật/tắt Enabled.");
            }

            // 4b. GearUpMonitor state machine & debounce.
            var fakeGu = new FakeGearUpProbe();
            var guMon = new GearUpMonitor(fakeGu);
            fakeGu.Snap = new(false, false, false, true, true, 0, 0, 0, 0);
            Need(guMon.Poll("wwm.exe").State == GearUpState.NotRunning, "GearUpMonitor: Chưa mở -> NotRunning.");
            // Open & idle before clicking Boost: gunetfilter driver stopped and 1 control socket must stay Idle.
            fakeGu.Snap = new(true, false, false, true, true, 1, 0, 0, 1);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Idle, "GearUpMonitor: Mở app chưa Boost (driver chưa bật, 1 control socket) -> Idle.");
            fakeGu.Snap = new(true, true, false, true, true, 1, 0, 0, 1);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Idle, "GearUpMonitor: Mở app chưa Boost (driver sẵn sàng, 1 control socket) -> Idle.");
            fakeGu.Snap = new(true, true, true, true, true, 4, 2, 0, 6);
            var guBoost = guMon.Poll("wwm.exe");
            Need(guBoost.State == GearUpState.Boosting && guBoost.StateChanged, "GearUpMonitor: Có relay & driver -> Boosting.");
            // Single-tick drop debounce must NOT false-alarm.
            fakeGu.Snap = new(true, true, true, true, true, 0, 0, 0, 0);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Boosting, "GearUpMonitor: Chống báo nhầm khi rớt relay 1 nhịp.");
            // 2nd consecutive tick drop while game running -> ConnectionError.
            var guDrop = guMon.Poll("wwm.exe");
            Need(guDrop.State == GearUpState.ConnectionError && guDrop.StateChanged, "GearUpMonitor: Rớt relay 2 nhịp liên tiếp -> ConnectionError.");
            // Recover to Boosting.
            fakeGu.Snap = new(true, true, true, true, true, 3, 1, 0, 4);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Boosting, "GearUpMonitor: Phục hồi kết nối -> Boosting.");
            // Driver gunetfilter stops mid-Boost -> ConnectionError.
            fakeGu.Snap = new(true, false, true, true, true, 1, 0, 0, 1);
            Need(guMon.Poll("wwm.exe").State == GearUpState.ConnectionError, "GearUpMonitor: Driver gunetfilter dừng giữa lúc Boost -> ConnectionError.");
            // Recover & test crash while game still running -> ConnectionError.
            fakeGu.Snap = new(true, true, true, true, true, 3, 1, 0, 4);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Boosting, "GearUpMonitor: Bật Boost lại trước test crash -> Boosting.");
            fakeGu.Snap = new(false, false, true, true, true, 0, 0, 0, 0);
            Need(guMon.Poll("wwm.exe").State == GearUpState.ConnectionError, "GearUpMonitor: GearUP crash giữa trận -> ConnectionError.");
            // Clean exit after game stops -> NotRunning.
            fakeGu.Snap = new(false, false, false, true, true, 0, 0, 0, 0);
            Need(guMon.Poll("wwm.exe").State == GearUpState.NotRunning, "GearUpMonitor: Đóng game sạch -> NotRunning.");
            // Clean Boost stop when game exits -> Idle.
            fakeGu.Snap = new(true, true, false, true, true, 3, 1, 0, 4);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Boosting, "GearUpMonitor: Bật Boost lại -> Boosting.");
            fakeGu.Snap = new(true, true, false, true, true, 0, 0, 0, 0);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Idle, "GearUpMonitor: Tắt Boost sạch -> Idle.");

            // 4c. NotificationService cooldown & dynamic icons.
            bool notifyFlag = true;
            using (var ns = new NotificationService(null, SystemIcons.Information, () => notifyFlag))
            {
                var t0 = DateTimeOffset.UtcNow;
                Need(ns.GetIcon(TrayHealth.ActiveOk) != null && ns.GetIcon(TrayHealth.WarningError) != null,
                    "NotificationService tạo icon chấm màu trạng thái không lỗi.");
                Need(ns.TryRecordNotification("k", "m1", 20, t0) &&
                    !ns.TryRecordNotification("k", "m1", 20, t0.AddSeconds(5)) &&
                    ns.TryRecordNotification("k", "m1", 20, t0.AddSeconds(25)),
                    "NotificationService chống spam theo cooldown 20s.");
                notifyFlag = false;
                Need(!ns.TryRecordNotification("k2", "m2", 20, t0),
                    "NotificationService tôn trọng cờ tắt thông báo.");
            }

            // NotifyIcon + NotificationService teardown order regression test.
            var trayNormal = new NotifyIcon { Icon = SystemIcons.Information, Visible = false };
            var nsNormal = new NotificationService(trayNormal, SystemIcons.Information, () => true);
            nsNormal.SetTrayHealth(TrayHealth.ActiveOk, "Test Normal");
            trayNormal.Visible = false;
            trayNormal.Icon = null;
            trayNormal.Dispose();
            nsNormal.Dispose();

            var trayReverse = new NotifyIcon { Icon = SystemIcons.Information, Visible = false };
            var nsReverse = new NotificationService(trayReverse, SystemIcons.Information, () => true);
            nsReverse.SetTrayHealth(TrayHealth.WarningError, "Test Reverse");
            nsReverse.Dispose();
            trayReverse.Visible = false;
            trayReverse.Dispose();
            Need(true, "NotifyIcon + NotificationService đóng sạch không ném ObjectDisposedException.");

            // 5. Channel advisor.
            Need(WifiChannelAdvisor.ParseIeChannelWidth(new byte[] { 61, 2, 36, 1, 192, 3, 1, 42, 0 }, "2,4 GHz") <= 40,
                "Giới hạn độ rộng kênh 2,4 GHz <= 40 MHz.");
            var bss = new[]
            {
                new WifiBss("Mine", "AA1122334455", "5 GHz", 108, 5540, 80, -43, 98, "Wi-Fi 6", true, true),
                new WifiBss("Other", "BB1122334455", "5 GHz", 36, 5180, 80, -48, 90, "Wi-Fi 6", false, false)
            };
            var adv = WifiChannelAdvisor.Analyze(bss, "AA1122334455", 108, "5 GHz", "Wi-Fi");
            Need(adv.CurrentIsDfs && adv.Scores5Ghz[0].Channel is >= 149 and <= 161,
                "Tư vấn kênh cảnh báo DFS và ưu tiên kênh 80 MHz non-DFS (149..161).");

            Need(Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories).Length == 0,
                "Không sinh bất kỳ tệp nhật ký .jsonl nào.");

            string lnkTest = Path.Combine(root, "test-shortcut.lnk");
            TaskbarIdentity.CreateShortcut(lnkTest, @"C:\Wififix\artifacts\win-x64\WiFiGameOptimizer.exe", "Test");
            Need(File.Exists(lnkTest) && new FileInfo(lnkTest).Length > 200,
                "Tạo shortcut .lnk gắn AppUserModelID thành công.");

            report.WriteLine("PASS: StateStore, GameMode, NIC Tuner, QoS, BgThrottle, Orchestrator, ChannelAdvisor");
            return 0;
        }
        catch (Exception ex)
        {
            report.WriteLine(ex);
            return 1;
        }

        static string? qosStateStorePolicyStore(StateStore s) =>
            s.Load<GameQosBackup>("qos-backup.json")?.PolicyStore;

        void Need(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            report.WriteLine("OK " + message);
        }
    }

    sealed class FakeWifiRuntimeBackend(Guid adapter) : IWifiRuntimeBackend
    {
        public bool? BackgroundScan { get; set; }
        public bool? MediaStreaming { get; set; }
        public uint AcPower { get; set; }
        public uint DcPower { get; set; }
        public bool FailPowerVerify { get; set; }
        public bool HandleOpen { get; private set; }
        readonly Guid scheme = Guid.NewGuid();

        public bool? ReadWlanBool(Guid id, int opcode, out uint error)
        {
            error = 0;
            if (id != adapter) { error = 1168; return null; }
            return opcode == WifiGameMode.OpcodeBackgroundScan ? BackgroundScan : MediaStreaming;
        }

        public uint WriteWlanBool(Guid id, int opcode, bool value)
        {
            if (id != adapter) return 1168;
            HandleOpen = true;
            if (opcode == WifiGameMode.OpcodeBackgroundScan) { BackgroundScan = value; return 0; }
            MediaStreaming = value;
            return 0;
        }

        public void ReleaseSessionHandle() => HandleOpen = false;
        public (Guid Scheme, uint Ac, uint Dc)? ReadWifiPowerPlan() => (scheme, AcPower, DcPower);
        public bool WriteWifiPowerPlan(Guid s, uint ac, uint dc)
        {
            if (s != scheme) return false;
            if (FailPowerVerify) return true;
            AcPower = ac;
            DcPower = dc;
            return true;
        }
    }

    sealed class FakeNicBackend : INicPropertyBackend
    {
        readonly Guid adapter;
        readonly NicProperty[] template;
        public Dictionary<string, string> Props { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool GatewayReachable { get; set; } = true;
        public int WriteCount { get; set; }

        public FakeNicBackend(Guid adapter, NicProperty[] template)
        {
            this.adapter = adapter;
            this.template = template;
            foreach (var p in template) Props[p.Keyword] = p.CurrentValue;
        }

        public NicProperty[] ReadProperties(Guid id) => id != adapter ? Array.Empty<NicProperty>()
            : template.Select(p => p with
            {
                CurrentValue = Props[p.Keyword],
                CurrentDisplay = p.Options.TryGetValue(Props[p.Keyword], out var d) ? d : Props[p.Keyword]
            }).ToArray();

        public Task WriteProperties(Guid id, Dictionary<string, string> values)
        {
            if (id != adapter) throw new InvalidOperationException();
            WriteCount++;
            foreach (var (k, v) in values) Props[k] = v;
            return Task.CompletedTask;
        }

        public Task<bool> VerifyGatewayReachable(Guid id, string gateway, int timeoutSeconds) => Task.FromResult(GatewayReachable);
    }

    sealed class FakeGameQosBackend : IGameQosBackend
    {
        public Dictionary<string, (string Store, int Dscp)> Policies { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? NlaValue { get; set; }
        public bool ThrowOnCreate { get; set; }

        public Task<string> CreatePolicies((string PolicyName, string Executable)[] entries, int dscp)
        {
            if (ThrowOnCreate) throw new InvalidOperationException("Fake QoS error");
            foreach (var (policyName, _) in entries)
                Policies[policyName] = ("ActiveStore", dscp);
            return Task.FromResult("ActiveStore");
        }

        public Task RemovePolicies(string[] policyNames, string policyStore)
        {
            foreach (string policyName in policyNames)
                Policies.Remove(policyName);
            return Task.CompletedTask;
        }

        public Task<bool> PolicyExists(string policyName, string policyStore) =>
            Task.FromResult(Policies.TryGetValue(policyName, out var entry) &&
                string.Equals(entry.Store, policyStore, StringComparison.OrdinalIgnoreCase));

        public string? ReadNlaDisabled() => NlaValue;
        public void WriteNlaDisabled(string? value) => NlaValue = value;
    }

    sealed class FakeGearUpProbe : IGearUpProbe
    {
        public GearUpProbeSnapshot Snap { get; set; } = new(false, false, false, true, true, 0, 0, 0, 0);
        public GearUpProbeSnapshot Probe(string gameExecutable) => Snap;
    }

    sealed class FakeBgThrottleBackend : IBgThrottleBackend
    {
        public Dictionary<string, long> Policies { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int CreateBatchCount { get; private set; }
        public int RemoveBatchCount { get; private set; }

        public Task CreateThrottles(BgThrottleRule[] rules)
        {
            CreateBatchCount++;
            foreach (var r in rules) Policies[r.PolicyName] = r.MbpsLimit * 1_000_000L;
            return Task.CompletedTask;
        }

        public Task RemoveThrottles(string[] policyNames)
        {
            RemoveBatchCount++;
            foreach (string name in policyNames) Policies.Remove(name);
            return Task.CompletedTask;
        }
    }
}
