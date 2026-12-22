using System;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WiFiGameOptimizer.Tests;

[TestClass]
public sealed class OptimizerOrchestratorTests
{
    string? tempDir;

    [TestInitialize]
    public void Setup() => tempDir = TestPaths.CreateTempDir("orch");

    [TestCleanup]
    public void Cleanup() => TestPaths.DeleteDirSafe(tempDir);

    static WifiAdapter MakeAdapter() =>
        new(Guid.NewGuid(), "Wi-Fi", "Realtek RTL8852BE", 12, "192.168.1.50", "192.168.1.1", 1201);

    [TestMethod]
    public async Task EnableAll_WithAllowAdapterRestartFalse_SkipsBothNicPropsAndRsc()
    {
        var wifi = MakeAdapter();
        var rt = new TestWifiRuntimeBackend(wifi.Id);
        var nic = new TestNicBackend(wifi.Id) { RscSupported = true, RscIpv4 = true, RscIpv6 = true };
        var qos = new TestGameQosBackend();
        var bg = new TestBgThrottleBackend();
        var orch = new OptimizerOrchestrator(new StateStore(tempDir), rt, nic, qos, bg);

        var result = await orch.EnableAll(wifi, new OptimizerSettings { GameExecutable = "wwm.exe" }, allowAdapterRestart: false);

        Assert.IsFalse(result.HasErrors);
        Assert.AreEqual(0, nic.WriteCount);
        Assert.AreEqual(0, nic.RscWriteCount);
        Assert.IsTrue(nic.RscIpv4 && nic.RscIpv6);
        Assert.IsTrue(orch.IsSessionActive);
        Assert.IsTrue(rt.HandleOpen);
        Assert.AreEqual(2, qos.Policies.Count);
        Assert.AreEqual(7, bg.Policies.Count);
        StringAssert.Contains(result.Summary, "bỏ qua chỉnh/restart card");
    }

    [TestMethod]
    public async Task ApplyCombinedSessionAsync_IsolatesPartialFailures()
    {
        var wifi = MakeAdapter();
        var qos = new TestGameQosBackend();
        var bg = new TestBgThrottleBackend { CurrentCost = "Unrestricted" };
        var orch = new OptimizerOrchestrator(
            new StateStore(tempDir),
            new TestWifiRuntimeBackend(wifi.Id),
            new TestNicBackend(wifi.Id),
            qos,
            bg);
        var settings = new OptimizerSettings { GameExecutable = "wwm.exe" };

        int calls = 0;
        var resQosOk = await orch.ApplyCombinedSessionAsync(settings, (_, _) =>
        {
            calls++;
            return Task.FromResult("QOS_OK\nTHROTTLE_ERR:rate fail");
        });
        Assert.AreEqual(1, calls);
        Assert.IsTrue(resQosOk.HasErrors);
        Assert.IsTrue(orch.Qos.Current?.Active == true);
        Assert.AreEqual("1", qos.NlaValue);
        Assert.IsNull(orch.Throttle.Current);
        Assert.AreEqual("Unrestricted", bg.CurrentCost);

        await orch.RestoreAllDefaults();
        Assert.IsNull(qos.NlaValue);

        var resThrottleOk = await orch.ApplyCombinedSessionAsync(settings, (_, _) =>
        {
            calls++;
            return Task.FromResult("QOS_ERR:access denied\nTHROTTLE_OK");
        });
        Assert.AreEqual(2, calls);
        Assert.IsTrue(resThrottleOk.HasErrors);
        Assert.IsNull(orch.Qos.Current);
        Assert.IsNull(qos.NlaValue);
        Assert.IsTrue(orch.Throttle.Current?.Active == true);
        Assert.AreEqual("Fixed", bg.CurrentCost);

        await orch.RestoreAllDefaults();
        Assert.AreEqual("Unrestricted", bg.CurrentCost);
    }

    [TestMethod]
    public async Task SetThrottlePaused_TogglesBackgroundThrottleMidSession()
    {
        var wifi = MakeAdapter();
        var rt = new TestWifiRuntimeBackend(wifi.Id);
        var nic = new TestNicBackend(wifi.Id);
        var qos = new TestGameQosBackend();
        var bg = new TestBgThrottleBackend();
        var orch = new OptimizerOrchestrator(new StateStore(tempDir), rt, nic, qos, bg);
        var settings = new OptimizerSettings { GameExecutable = "wwm.exe" };

        await orch.EnableAll(wifi, settings, allowAdapterRestart: false);
        Assert.IsFalse(orch.IsThrottlePaused);
        Assert.AreEqual(7, bg.Policies.Count);
        Assert.AreEqual("Fixed", bg.CurrentCost);

        string? pauseMsg = await orch.SetThrottlePaused(true, settings, wifi);
        Assert.IsNotNull(pauseMsg);
        Assert.IsTrue(orch.IsThrottlePaused);
        Assert.IsTrue(orch.IsSessionActive, "GameMode must stay active while throttle is paused.");
        Assert.IsNull(orch.Throttle.Current);
        Assert.AreEqual(0, bg.Policies.Count);
        Assert.AreEqual("Unrestricted", bg.CurrentCost);

        string? resumeMsg = await orch.SetThrottlePaused(false, settings, wifi);
        Assert.IsNotNull(resumeMsg);
        Assert.IsFalse(orch.IsThrottlePaused);
        Assert.IsTrue(orch.Throttle.Current?.Active == true);
        Assert.AreEqual(7, bg.Policies.Count);
        Assert.AreEqual("Fixed", bg.CurrentCost);
    }

    [TestMethod]
    public async Task SemaphoreGuard_SerializesConcurrentEnableAndDisableWithoutCorruptingState()
    {
        var wifi = MakeAdapter();
        var rt = new TestWifiRuntimeBackend(wifi.Id);
        var nic = new TestNicBackend(wifi.Id);
        var qos = new TestGameQosBackend();
        var bg = new TestBgThrottleBackend();
        var orch = new OptimizerOrchestrator(new StateStore(tempDir), rt, nic, qos, bg);
        var settings = new OptimizerSettings { GameExecutable = "wwm.exe" };

        var t1 = orch.EnableAll(wifi, settings, allowAdapterRestart: false);
        var t2 = orch.DisableSession();
        await Task.WhenAll(t1, t2);

        // Final state after sequential completion of EnableAll then DisableSession must be clean & consistent.
        Assert.IsFalse(orch.IsSessionActive);
        Assert.IsFalse(rt.HandleOpen);
        Assert.IsNull(orch.Throttle.Current);
        Assert.AreEqual(0, bg.Policies.Count);
    }
}
