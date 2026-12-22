using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WiFiGameOptimizer;

static class Verification
{
    public static async Task<int> Run(bool live, string root)
    {
        Directory.CreateDirectory(root);
        using var report = new StreamWriter(Path.Combine(root, "verification.txt"));
        string? storePath = null;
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

            storePath = Path.Combine(root, "unit-" + Guid.NewGuid().ToString("N"));
            var storeUnit = new StateStore(storePath);
            var wifiMock = new WifiAdapter(Guid.NewGuid(), "Wi-Fi", "Realtek RTL8852BE", 12, "192.168.1.50", "192.168.1.1", 1201);

            // 1. StateStore settings round-trip + cache hit + v1.0 migration + multi-game parser.
            var defaultSettings = storeUnit.LoadSettings();
            storeUnit.SaveSettings(defaultSettings with { GameExecutable = "valorant.exe", NotifyMode = NotificationMode.ErrorsOnly });
            Need(storeUnit.LoadSettings().GameExecutable == "valorant.exe" &&
                storeUnit.LoadSettings().NotifyMode == NotificationMode.ErrorsOnly &&
                storeUnit.LoadSettings().EnableNotifications,
                "StateStore lưu và đồng bộ NotifyMode / EnableNotifications đúng.");

            File.Delete(Path.Combine(storePath, "settings.json"));
            Need(storeUnit.LoadSettings().GameExecutable == "valorant.exe",
                "StateStore dùng cache RAM tránh đọc lại đĩa.");

            Need(storeUnit.Load<NlaBackup>("missing.json") == null && storeUnit.Load<NlaBackup>("missing.json") == null,
                "StateStore cache an toàn giá trị null.");

            storeUnit.Save("shared.json", new NlaBackup("1"));
            Need(storeUnit.Load<NlaBackup>("shared.json")?.OriginalNlaValue == "1",
                "StateStore đọc đúng kiểu dữ liệu từ cache.");
            storeUnit.Save("shared.json", new GameQosBackup("WFR_Game_wwmexe", "wwm.exe", 46, true, "0", true));
            Need(storeUnit.Load<NlaBackup>("shared.json")?.OriginalNlaValue != "1" &&
                storeUnit.Load<GameQosBackup>("shared.json")?.PolicyName == "WFR_Game_wwmexe",
                "StateStore vô hiệu hóa cache cũ cùng tên tệp khi lưu kiểu mới.");

            var v10StorePath = Path.Combine(storePath, "v10mig");
            Directory.CreateDirectory(v10StorePath);
            File.WriteAllText(Path.Combine(v10StorePath, "settings.json"),
                "{\"GameExecutable\":\"wwm.exe\",\"EnableNotifications\":false,\"MinimizeToTrayWhenActive\":false}",
                Encoding.UTF8);
            var v10Settings = new StateStore(v10StorePath).LoadSettings();
            Need(v10Settings.NotifyMode == NotificationMode.Off &&
                v10Settings.MinimizeToTrayAlways == false &&
                v10Settings.AutoOptimizeOnGame &&
                v10Settings.AutoOffWhenIdle &&
                v10Settings.AutoOffDelaySeconds == 45 &&
                v10Settings.BlockBackgroundDownloadsInSession,
                "StateStore di trú cài đặt v1.0 sang v1.1 giữ đúng mặc định mới.");

            var parsedGames = OptimizerSettings.ParseGameExecutables("wwm.exe; valorant.exe , WWM.EXE\ncsl.exe");
            Need(parsedGames.SequenceEqual(new[] { "wwm.exe", "valorant.exe", "csl.exe" }),
                "ParseGameExecutables tách nhiều game và khử trùng lặp không phân biệt hoa/thường.");

            // 2. WifiGameMode persistent handle + PCIe ASPM + EnsureApplied + rollback.
            var fakeGm = new FakeWifiRuntimeBackend(wifiMock.Id)
            {
                BackgroundScan = true, MediaStreaming = false, AcPower = 2, DcPower = 3, AcAspm = 1, DcAspm = 2
            };
            var gmUnit = new WifiGameMode(storeUnit, fakeGm);
            gmUnit.Enable(wifiMock);
            Need(fakeGm.BackgroundScan == false && fakeGm.MediaStreaming == true &&
                fakeGm.AcPower == 0 && fakeGm.DcPower == 0 &&
                fakeGm.AcAspm == 0 && fakeGm.DcAspm == 0 && fakeGm.HandleOpen,
                "WifiGameMode tắt quét nền, bật Media Streaming, Power Max Perf và PCIe ASPM Off.");

            // Simulate wlansvc reverting background scan after sleep/reconnect -> EnsureApplied restores it on a fresh handle.
            fakeGm.BackgroundScan = true;
            int prevRelease = fakeGm.ReleaseCount;
            string? reapplied = gmUnit.EnsureApplied(wifiMock);
            Need(!string.IsNullOrEmpty(reapplied) && fakeGm.ReleaseCount > prevRelease && fakeGm.BackgroundScan == false,
                "WifiGameMode.EnsureApplied tự mở lại WLAN handle và áp lại khi wlansvc hoàn nguyên.");

            gmUnit.Disable();
            Need(fakeGm.BackgroundScan == true && fakeGm.MediaStreaming == false &&
                fakeGm.AcPower == 2 && fakeGm.DcPower == 3 &&
                fakeGm.AcAspm == 1 && fakeGm.DcAspm == 2 &&
                !fakeGm.HandleOpen && gmUnit.Pending == null,
                "WifiGameMode khôi phục nguyên trạng (gồm PCIe ASPM) và đóng WLAN handle khi tắt.");

            // Graceful skip when PCIe ASPM is unsupported/locked.
            var noAspmBackend = new FakeWifiRuntimeBackend(wifiMock.Id)
            {
                BackgroundScan = true, MediaStreaming = false, AcPower = 2, DcPower = 2, AspmSupported = false
            };
            var gmNoAspm = new WifiGameMode(new StateStore(Path.Combine(storePath, "gm-noaspm")), noAspmBackend);
            gmNoAspm.Enable(wifiMock);
            Need(gmNoAspm.Pending is { Active: true, AppliedPcieAspm: false },
                "WifiGameMode bỏ qua êm PCIe ASPM khi máy không hỗ trợ.");
            gmNoAspm.Disable();

            var failGm = new FakeWifiRuntimeBackend(wifiMock.Id) { BackgroundScan = true, MediaStreaming = false, AcPower = 2, DcPower = 2, FailPowerVerify = true };
            var gmFail = new WifiGameMode(storeUnit, failGm);
            try { gmFail.Enable(wifiMock); throw new Exception("Expected GameMode rollback"); }
            catch (InvalidOperationException)
            {
                Need(failGm.BackgroundScan == true && !failGm.HandleOpen && gmFail.Pending == null,
                    "WifiGameMode tự rollback khi xác minh Power Plan thất bại.");
            }

            // 3. WifiAdapterTuner (Realtek + Intel + WDI RSC + !wrote backup preservation + Gateway rollback).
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

            // !wrote backup preservation: prior nic-backup.json must survive if WriteProperties throws before writing.
            var fakeNicPreserve = new FakeNicBackend(wifiMock.Id, rtlProps) { GatewayReachable = true };
            var nicPreserveStore = new StateStore(Path.Combine(storePath, "nic-preserve"));
            var nicPreserve = new WifiAdapterTuner(nicPreserveStore, fakeNicPreserve);
            await nicPreserve.Apply(wifiMock, WifiAdapterTuner.Recommend(rtlProps));
            Need(nicPreserve.Backup is { Verified: true, AppliedRsc: true } && !fakeNicPreserve.RscIpv4 && !fakeNicPreserve.RscIpv6,
                "WifiAdapterTuner lưu sao lưu Driver + WDI RSC và tắt RSC.");
            fakeNicPreserve.Props["LpsEn"] = "2";
            fakeNicPreserve.ThrowOnWrite = true;
            try { await nicPreserve.Apply(wifiMock, WifiAdapterTuner.Recommend(fakeNicPreserve.ReadProperties(wifiMock.Id))); throw new Exception("Expected WriteProperties throw"); }
            catch (InvalidOperationException)
            {
                Need(nicPreserve.Backup is { Verified: true } && nicPreserve.Backup.OriginalValues["LpsEn"] == "2",
                    "WifiAdapterTuner bảo toàn nic-backup.json cũ khi lỗi xảy ra trước lúc ghi (!wrote).");
            }
            fakeNicPreserve.ThrowOnWrite = false;
            await nicPreserve.Restore();
            Need(fakeNicPreserve.RscIpv4 && fakeNicPreserve.RscIpv6 && nicPreserve.Backup == null,
                "WifiAdapterTuner khôi phục cả thuộc tính Driver lẫn WDI RSC.");

            // 4. OptimizerOrchestrator 1-click lifecycle + allowAdapterRestart: false + SetThrottlePaused + Batch partial failure.
            var orchStore = new StateStore(Path.Combine(storePath, "orch"));
            var fakeNic = new FakeNicBackend(wifiMock.Id, rtlProps) { GatewayReachable = true };
            var fakeQos = new FakeGameQosBackend();
            var fakeBg = new FakeBgThrottleBackend { CurrentCost = "Unrestricted", SuspendedBits = new[] { "11111111-1111-1111-1111-111111111111" } };
            var fakeRt = new FakeWifiRuntimeBackend(wifiMock.Id) { BackgroundScan = true, MediaStreaming = false, AcPower = 2, DcPower = 2, AcAspm = 1, DcAspm = 2 };
            var orch = new OptimizerOrchestrator(orchStore, fakeRt, fakeNic, fakeQos, fakeBg);
            var settings = new OptimizerSettings { GameExecutable = "wwm.exe" };

            // allowAdapterRestart: false must skip BOTH NicTuner.Apply (WriteCount==0) AND WriteRscState (RscWriteCount==0).
            var rNoRestart = await orch.EnableAll(wifiMock, settings, allowAdapterRestart: false);
            Need(!rNoRestart.HasErrors && fakeNic.WriteCount == 0 && fakeNic.RscWriteCount == 0 &&
                orch.IsSessionActive && fakeRt.HandleOpen && fakeBg.Policies.Count == 7 &&
                fakeBg.CurrentCost == "Fixed" && orch.Throttle.Current?.AppliedMetered == true,
                "allowAdapterRestart=false bỏ qua cả chỉnh Driver lẫn WDI RSC khi Game/GearUP đang chạy.");

            // Pause & resume throttle mid-session.
            await orch.SetThrottlePaused(true, settings, wifiMock);
            Need(orch.IsThrottlePaused && orch.Throttle.Current == null && fakeBg.Policies.Count == 0 && fakeBg.CurrentCost == "Unrestricted",
                "SetThrottlePaused(true) gỡ tạm giới hạn tải nền và khôi phục Metered/BITS.");
            await orch.SetThrottlePaused(false, settings, wifiMock);
            Need(!orch.IsThrottlePaused && orch.Throttle.Current?.Active == true && fakeBg.Policies.Count == 7 && fakeBg.CurrentCost == "Fixed",
                "SetThrottlePaused(false) bật lại giới hạn tải nền giữa phiên.");
            await orch.DisableSession();

            var r1 = await orch.EnableAll(wifiMock, settings);
            Need(!r1.HasErrors && orch.IsSessionActive && fakeRt.HandleOpen && fakeNic.Props["LpsEn"] == "0" &&
                fakeQos.Policies["WFR_Game_wwmexe"] == ("ActiveStore", 46) &&
                fakeQos.Policies["WFR_Game_gearupboosterexe"] == ("ActiveStore", 46) &&
                fakeQos.Policies.Count == 2 && fakeQos.NlaValue == "1" &&
                qosStateStorePolicyStore(orchStore) == "ActiveStore" &&
                orch.Qos.Current?.ExtraPolicyNames?.Length == 1 &&
                fakeBg.Policies.Count == 7 && fakeBg.CreateBatchCount >= 2,
                "Orchestrator bật trọn bộ 1 chạm (ActiveStore QoS game + GearUP + batch 7 app nền).");

            await orch.DisableSession();
            Need(!orch.IsSessionActive && !fakeRt.HandleOpen && fakeRt.BackgroundScan == true && fakeBg.Policies.Count == 0 &&
                fakeNic.Props["LpsEn"] == "0" && fakeQos.Policies.Count == 2 && fakeBg.CurrentCost == "Unrestricted",
                "DisableSession hoàn nguyên Game Mode + giới hạn nền + Metered nhưng giữ Driver + DSCP.");

            fakeNic.WriteCount = 0;
            fakeNic.RscWriteCount = 0;
            var r2 = await orch.EnableAll(wifiMock, settings);
            Need(!r2.HasErrors && fakeNic.WriteCount == 0 && fakeNic.RscWriteCount == 0 && orch.IsSessionActive &&
                fakeQos.Policies["WFR_Game_wwmexe"] == ("ActiveStore", 46) &&
                fakeQos.Policies["WFR_Game_gearupboosterexe"] == ("ActiveStore", 46),
                "EnableAll lần 2 bỏ qua ghi lại Driver/RSC khi đã tối ưu sẵn và giữ ActiveStore DSCP.");

            // Reboot simulation for ActiveStore QoS (Idea 6): policy vanished from memory,
            // SyncActiveState clears qos-backup.json and saves nla-backup.json WITHOUT wiping Do not use NLA,
            // while explicit Remove() / RestoreAllDefaults() DOES restore OriginalNlaValue.
            fakeQos.Policies.Clear();
            bool clearedAfterReboot = await orch.Qos.SyncActiveState();
            Need(clearedAfterReboot && orch.Qos.Current == null && orch.Qos.PendingNla != null && fakeQos.NlaValue == "1",
                "SyncActiveState xóa qos-backup.json & giữ nla-backup.json mà không xóa Do not use NLA giữa các lần boot.");

            // Re-apply DSCP then RestoreAllDefaults.
            await orch.EnableAll(wifiMock, settings with { AutoDriver = false });
            await orch.RestoreAllDefaults();
            Need(!orch.IsSessionActive && !fakeRt.HandleOpen && fakeBg.Policies.Count == 0 &&
                fakeQos.Policies.Count == 0 && fakeQos.NlaValue == null && orch.Qos.PendingNla == null &&
                fakeNic.Props["LpsEn"] == "2" && fakeNic.RscIpv4 && fakeNic.RscIpv6,
                "RestoreAllDefaults hoàn nguyên 100% Driver + RSC + DSCP + NLA + Game Mode + Giới hạn nền.");

            // ApplyCombinedSessionAsync partial-failure isolation.
            var batchStore = new StateStore(Path.Combine(storePath, "batch"));
            var batchQos = new FakeGameQosBackend();
            var batchBg = new FakeBgThrottleBackend { CurrentCost = "Unrestricted" };
            var batchOrch = new OptimizerOrchestrator(batchStore,
                new FakeWifiRuntimeBackend(wifiMock.Id), new FakeNicBackend(wifiMock.Id, rtlProps), batchQos, batchBg);
            var batchRes1 = await batchOrch.ApplyCombinedSessionAsync(settings, (_, _) => Task.FromResult("QOS_OK\nTHROTTLE_ERR:boom"));
            Need(batchRes1.HasErrors && batchOrch.Qos.Current?.Active == true && batchQos.NlaValue == "1" && batchOrch.Throttle.Current == null,
                "ApplyCombinedSessionAsync cô lập lỗi Throttle mà vẫn giữ QoS thành công.");
            await batchOrch.RestoreAllDefaults();
            var batchRes2 = await batchOrch.ApplyCombinedSessionAsync(settings, (_, _) => Task.FromResult("QOS_ERR:denied\nTHROTTLE_OK"));
            Need(batchRes2.HasErrors && batchOrch.Qos.Current == null && batchQos.NlaValue == null && batchOrch.Throttle.Current?.Active == true,
                "ApplyCombinedSessionAsync cô lập lỗi QoS, hoàn nguyên NLA nhưng vẫn giữ Throttle.");
            await batchOrch.RestoreAllDefaults();

            // BackgroundThrottle exclusion of configured games + gearup_booster.exe.
            var filteredApps = BackgroundThrottleManager.ParseApps(
                "wwm.exe, gearup_booster.exe, chrome.exe, valorant.exe",
                3,
                new[] { "wwm.exe, valorant.exe" }).ToArray();
            Need(filteredApps.Length == 1 && filteredApps[0].Executable == "chrome.exe",
                "BackgroundThrottle tự loại trừ tất cả Game và gearup_booster.exe.");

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
            Need(recovered != null && !fakeRt.HandleOpen && fakeRt.BackgroundScan == true && fakeBg.Policies.Count == 0 && fakeBg.CurrentCost == "Unrestricted",
                "Khôi phục tự động toàn bộ trạng thái tạm (gồm ASPM & Metered) khi mở lại sau sự cố.");

            // Theme StyledButton state across Enabled transitions.
            using (var btn = Theme.Button("Test", true))
            {
                Theme.StyleButton(btn, Theme.Green, Theme.Base);
                btn.Enabled = false;
                btn.Enabled = true;
                Need(btn.BackColor == Theme.Green && btn.ForeColor == Theme.Base,
                    "StyledButton giữ nguyên màu xanh lá (Theme.Green) sau khi bật/tắt Enabled.");
            }

            // 4b. GearUpMonitor state machine, debounce, LocalWifiLag & TunnelStalled.
            var fakeGu = new FakeGearUpProbe();
            var guMon = new GearUpMonitor(fakeGu);
            fakeGu.Snap = new(false, false, false, true, true, 0, 0, 0, 0);
            Need(guMon.Poll("wwm.exe").State == GearUpState.NotRunning, "GearUpMonitor: Chưa mở -> NotRunning.");
            fakeGu.Snap = new(true, false, false, true, true, 1, 0, 0, 1);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Idle, "GearUpMonitor: Mở app chưa Boost (driver chưa bật, 1 control socket) -> Idle.");
            fakeGu.Snap = new(true, true, false, true, true, 1, 0, 0, 1);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Idle, "GearUpMonitor: Mở app chưa Boost (driver sẵn sàng, 1 control socket) -> Idle.");
            fakeGu.Snap = new(true, true, true, true, true, 4, 2, 0, 6, GatewayRttMs: 5);
            var guBoost = guMon.Poll("wwm.exe");
            Need(guBoost.State == GearUpState.Boosting && guBoost.StateChanged && guBoost.GameRunning && !guBoost.LocalWifiLag,
                "GearUpMonitor: Có relay & driver -> Boosting + GameRunning.");

            // Local Wi-Fi lag detection (> 40ms for 2 ticks) must NOT falsely set ConnectionError.
            fakeGu.Snap = new(true, true, true, true, true, 4, 2, 0, 6, GatewayRttMs: 65);
            Need(!guMon.Poll("wwm.exe").LocalWifiLag, "GearUpMonitor: Spike RTT 1 nhịp chưa cảnh báo lag nội bộ.");
            var guLag = guMon.Poll("wwm.exe");
            Need(guLag.State == GearUpState.Boosting && guLag.LocalWifiLag && guLag.ShortText.Contains("Wi-Fi nội bộ lag"),
                "GearUpMonitor: RTT Gateway > 40ms 2 nhịp cảnh báo Wi-Fi nội bộ lag mà không báo nhầm lỗi GearUP.");

            // TunnelStalled: proxy mode (>=3 ticks) vs kernel-only mode (>=10 ticks).
            var stallProxy = new TunnelStallTracker();
            stallProxy.Update(true, 1000, 1);
            Need(!stallProxy.Update(true, 1000, 1) && !stallProxy.Update(true, 1000, 1) && stallProxy.Update(true, 1000, 1),
                "TunnelStallTracker: Proxy mode báo treo sau 3 nhịp 0 B/s.");
            var stallKernel = new TunnelStallTracker();
            stallKernel.Update(true, 1000, 0);
            bool premature = false;
            for (int i = 0; i < 9; i++) premature |= stallKernel.Update(true, 1000, 0);
            Need(!premature && stallKernel.Update(true, 1000, 0),
                "TunnelStallTracker: Kernel-only mode yêu cầu 10 nhịp 0 B/s để tránh báo nhầm.");

            fakeGu.Snap = new(true, true, true, true, true, 4, 2, 0, 6, GatewayRttMs: 5, TunnelStalled: true);
            var guStalled = guMon.Poll("wwm.exe");
            Need(guStalled.State == GearUpState.ConnectionError && guStalled.ShortText.Contains("0 B/s"),
                "GearUpMonitor: TunnelStalled -> ConnectionError.");

            fakeGu.Snap = new(true, true, true, true, true, 4, 2, 0, 6);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Boosting, "GearUpMonitor: Phục hồi sau stall -> Boosting.");
            // Single-tick drop debounce must NOT false-alarm.
            fakeGu.Snap = new(true, true, true, true, true, 0, 0, 0, 0);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Boosting, "GearUpMonitor: Chống báo nhầm khi rớt relay 1 nhịp.");
            var guDrop = guMon.Poll("wwm.exe");
            Need(guDrop.State == GearUpState.ConnectionError && guDrop.StateChanged, "GearUpMonitor: Rớt relay 2 nhịp liên tiếp -> ConnectionError.");
            fakeGu.Snap = new(true, true, true, true, true, 3, 1, 0, 4);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Boosting, "GearUpMonitor: Phục hồi kết nối -> Boosting.");
            fakeGu.Snap = new(true, false, true, true, true, 1, 0, 0, 1);
            Need(guMon.Poll("wwm.exe").State == GearUpState.ConnectionError, "GearUpMonitor: Driver gunetfilter dừng giữa lúc Boost -> ConnectionError.");
            fakeGu.Snap = new(true, true, true, true, true, 3, 1, 0, 4);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Boosting, "GearUpMonitor: Bật Boost lại trước test crash -> Boosting.");
            fakeGu.Snap = new(false, false, true, true, true, 0, 0, 0, 0);
            Need(guMon.Poll("wwm.exe").State == GearUpState.ConnectionError, "GearUpMonitor: GearUP crash giữa trận -> ConnectionError.");
            fakeGu.Snap = new(false, false, false, true, true, 0, 0, 0, 0);
            Need(guMon.Poll("wwm.exe").State == GearUpState.NotRunning, "GearUpMonitor: Đóng game sạch -> NotRunning.");
            fakeGu.Snap = new(true, true, false, true, true, 3, 1, 0, 4);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Boosting, "GearUpMonitor: Bật Boost lại -> Boosting.");
            fakeGu.Snap = new(true, true, false, true, true, 0, 0, 0, 0);
            Need(guMon.Poll("wwm.exe").State == GearUpState.Idle, "GearUpMonitor: Tắt Boost sạch -> Idle.");

            // 4c. NotificationService modes, cooldown, click & dynamic icons.
            NotificationMode mode = NotificationMode.All;
            using (var ns = new NotificationService(null, SystemIcons.Information, () => mode, () => false))
            {
                var t0 = DateTimeOffset.UtcNow;
                Need(ns.GetIcon(TrayHealth.ActiveOk) != null && ns.GetIcon(TrayHealth.WarningError) != null,
                    "NotificationService tạo icon chấm màu trạng thái không lỗi.");
                Need(ns.TryRecordNotification("k", "m1", 20, t0) &&
                    !ns.TryRecordNotification("k", "m1", 20, t0.AddSeconds(5)) &&
                    ns.TryRecordNotification("k", "m1", 20, t0.AddSeconds(25)),
                    "NotificationService chống spam theo cooldown 20s.");
                mode = NotificationMode.ErrorsOnly;
                Need(!ns.TryRecordNotification("info1", "msg", 20, t0, ToolTipIcon.Info) &&
                    ns.TryRecordNotification("err1", "msg", 20, t0, ToolTipIcon.Error),
                    "NotificationService chế độ ErrorsOnly chỉ cho phép cảnh báo/lỗi.");
                mode = NotificationMode.Off;
                Need(!ns.TryRecordNotification("err2", "msg", 20, t0, ToolTipIcon.Error),
                    "NotificationService tôn trọng chế độ Off.");
                mode = NotificationMode.All;
                bool clicked = false;
                Need(ns.Notify("click_key", "Title", "Body", ToolTipIcon.Info, 0, () => clicked = true) &&
                    ns.LastKey == "click_key" && ns.InvokeLastClick() && clicked,
                    "NotificationService ghi nhận LastKey và thực thi hành động khi bấm popup.");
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

            // 5. Channel advisor (IE 11 QBSS, IE 221 WMM, 160 MHz overlap).
            var ieSample = new byte[]
            {
                61, 2, 36, 1,
                192, 3, 2, 42, 0,
                11, 5, 2, 0, 204, 0, 0,
                221, 7, 0x00, 0x50, 0xF2, 0x02, 0x01, 0x01, 0x00
            };
            Need(WifiChannelAdvisor.ParseIeChannelWidth(ieSample, "2,4 GHz") <= 40,
                "Giới hạn độ rộng kênh 2,4 GHz <= 40 MHz.");
            var parsedIe = WifiChannelAdvisor.ParseIes(ieSample, "5 GHz");
            Need(parsedIe.WidthMhz == 160 && parsedIe.QbssUtilPct == 80 && parsedIe.HasWmm == true,
                "WifiChannelAdvisor đọc đúng IE 192 (160 MHz), IE 11 (QBSS 80%) và IE 221 (WMM).");

            var bss = new[]
            {
                new WifiBss("Mine", "AA1122334455", "5 GHz", 108, 5540, 80, -43, 98, "Wi-Fi 6", true, true, QbssUtilPct: 15, HasWmm: false),
                new WifiBss("Other160", "BB1122334455", "5 GHz", 36, 5180, 160, -48, 90, "Wi-Fi 6", false, false, QbssUtilPct: 75, HasWmm: true)
            };
            var adv = WifiChannelAdvisor.Analyze(bss, "AA1122334455", 108, "5 GHz", "Wi-Fi");
            var ch52Score = adv.Scores5Ghz.First(s => s.Channel == 52);
            Need(adv.CurrentIsDfs && adv.Scores5Ghz[0].Channel is >= 149 and <= 161 &&
                ch52Score.OverlapAps == 1 && adv.Detail.Contains("WMM"),
                "Tư vấn kênh cảnh báo DFS + thiếu WMM, tính chồng lấn 160 MHz + QBSS và ưu tiên non-DFS (149..161).");

            Need(Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories).Length == 0,
                "Không sinh bất kỳ tệp nhật ký .jsonl nào.");

            string? srcDir = FindSrcDirectory();
            if (srcDir != null)
            {
                string[] forbidden =
                {
                    "Tcp" + "AckFrequency",
                    "TCP" + "NoDelay",
                    "Network" + "ThrottlingIndex",
                    "System" + "Responsiveness",
                    "Set-Dns" + "ClientServerAddress",
                    "netsh int" + "erface ip set dns",
                    "netsh int" + " tcp"
                };
                foreach (string cs in Directory.GetFiles(srcDir, "*.cs"))
                {
                    if (Path.GetFileName(cs).Equals("Verification.cs", StringComparison.OrdinalIgnoreCase)) continue;
                    string text = File.ReadAllText(cs, Encoding.UTF8);
                    foreach (string token in forbidden)
                    {
                        if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"Phát hiện mã placebo '{token}' trong {Path.GetFileName(cs)}.");
                    }
                }
                Need(true, "Kiểm tra anti-placebo mã nguồn đạt 100%.");
            }

            string lnkTest = Path.Combine(root, "test-shortcut.lnk");
            TaskbarIdentity.CreateShortcut(lnkTest, @"C:\Wififix\artifacts\win-x64\WiFiGameOptimizer.exe", "Test");
            Need(File.Exists(lnkTest) && new FileInfo(lnkTest).Length > 200,
                "Tạo shortcut .lnk gắn AppUserModelID thành công.");

            report.WriteLine("PASS: StateStore, GameMode, NIC Tuner, QoS, BgThrottle, Orchestrator, ChannelAdvisor, NotificationService");
            return 0;
        }
        catch (Exception ex)
        {
            report.WriteLine(ex);
            return 1;
        }
        finally
        {
            if (storePath != null && Directory.Exists(storePath))
            {
                try { Directory.Delete(storePath, recursive: true); }
                catch { }
            }
        }

        static string? FindSrcDirectory()
        {
            foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var dir = new DirectoryInfo(start);
                for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
                {
                    string candidate = Path.Combine(dir.FullName, "src");
                    if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "Program.cs")))
                        return candidate;
                }
            }
            return null;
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
        public uint AcAspm { get; set; } = 1;
        public uint DcAspm { get; set; } = 2;
        public bool AspmSupported { get; set; } = true;
        public bool FailPowerVerify { get; set; }
        public bool HandleOpen { get; private set; }
        public int ReleaseCount { get; private set; }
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

        public void ReleaseSessionHandle()
        {
            HandleOpen = false;
            ReleaseCount++;
        }

        public (Guid Scheme, uint Ac, uint Dc)? ReadWifiPowerPlan() => (scheme, AcPower, DcPower);
        public bool WriteWifiPowerPlan(Guid s, uint ac, uint dc)
        {
            if (s != scheme) return false;
            if (FailPowerVerify) return true;
            AcPower = ac;
            DcPower = dc;
            return true;
        }

        public (Guid Scheme, uint Ac, uint Dc)? ReadPcieAspm() =>
            AspmSupported ? (scheme, AcAspm, DcAspm) : null;

        public bool WritePcieAspm(Guid s, uint ac, uint dc)
        {
            if (!AspmSupported || s != scheme) return false;
            AcAspm = ac;
            DcAspm = dc;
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
        public bool ThrowOnWrite { get; set; }
        public bool RscSupported { get; set; } = true;
        public bool RscIpv4 { get; set; } = true;
        public bool RscIpv6 { get; set; } = true;
        public int RscWriteCount { get; set; }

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
            if (ThrowOnWrite) throw new InvalidOperationException("Fake WriteProperties error");
            WriteCount++;
            foreach (var (k, v) in values) Props[k] = v;
            return Task.CompletedTask;
        }

        public Task<bool> VerifyGatewayReachable(Guid id, string gateway, int timeoutSeconds) => Task.FromResult(GatewayReachable);

        public NicRscState? ReadRscState(Guid adapterId) =>
            adapterId == adapter && RscSupported ? new NicRscState(RscIpv4, RscIpv6) : null;

        public Task WriteRscState(Guid adapterId, bool ipv4, bool ipv6)
        {
            if (adapterId != adapter) throw new InvalidOperationException();
            if (!RscSupported) throw new NotSupportedException("RSC unsupported");
            RscWriteCount++;
            RscIpv4 = ipv4;
            RscIpv6 = ipv6;
            return Task.CompletedTask;
        }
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
        public string? CurrentCost { get; set; }
        public string[] SuspendedBits { get; set; } = Array.Empty<string>();
        public int DisableSuppressionCount { get; private set; }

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

        public Task<DownloadSuppressionSnapshot> CaptureDownloadSuppression(string? profileName)
        {
            string? orig = CurrentCost;
            return Task.FromResult(new DownloadSuppressionSnapshot(profileName, orig == "Fixed" ? null : orig, SuspendedBits));
        }

        public Task EnableDownloadSuppression(DownloadSuppressionSnapshot snapshot)
        {
            if (snapshot.OriginalCost != null)
                CurrentCost = "Fixed";
            return Task.CompletedTask;
        }

        public Task DisableDownloadSuppression(string? profileName, string? origCost, string[]? suspendedBits)
        {
            DisableSuppressionCount++;
            if (!string.IsNullOrWhiteSpace(origCost))
                CurrentCost = origCost;
            if (suspendedBits is { Length: > 0 })
                SuspendedBits = Array.Empty<string>();
            return Task.CompletedTask;
        }
    }
}
