using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WiFiGameOptimizer.Tests;

/// <summary>
/// WiFiFix must coexist with other apps that write the same power-plan settings
/// (e.g. 1-Click Gaming Optimizer: PCIe ASPM in Esports, plan switching in "Siêu mát"/Restore).
/// Rules: hold Max Perf / ASPM Off for the whole session on whatever plan is active,
/// never switch plans, never undo another app's later change, never fight in a loop.
/// </summary>
[TestClass]
public sealed class PowerPlanCoexistenceTests
{
    string? tempDir;

    [TestInitialize]
    public void Setup() => tempDir = TestPaths.CreateTempDir("coexist");

    [TestCleanup]
    public void Cleanup() => TestPaths.DeleteDirSafe(tempDir);

    static WifiAdapter MakeAdapter() =>
        new(Guid.NewGuid(), "Wi-Fi", "Realtek RTL8852BE", 12, "192.168.1.50", "192.168.1.1", 1201);

    [TestMethod]
    public void Restore_KeepsValueAnotherAppSetMidSession_InsteadOfLeavingAspmStuckOff()
    {
        var wifi = MakeAdapter();
        // Optimizer (Esports) already set ASPM AC = Off; DC untouched (2).
        var backend = new TestWifiRuntimeBackend(wifi.Id) { AcAspm = 0, DcAspm = 2 };
        var gm = new WifiGameMode(new StateStore(tempDir), backend);
        gm.Enable(wifi);
        Assert.AreEqual(0u, backend.DcAspm);

        // Optimizer "Khôi phục" while WiFiFix session is still active: AC back to the real default (1).
        backend.AcAspm = 1;

        gm.Disable();
        Assert.AreEqual(1u, backend.AcAspm, "the other app's later value must survive WiFiFix's restore");
        Assert.AreEqual(2u, backend.DcAspm, "WiFiFix still hands back what it alone changed");
    }

    [TestMethod]
    public void PlanSwitchMidSession_NewPlanIsHeld_AndActivePlanIsNeverSwitchedBack()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id) { AcPower = 2, DcPower = 3, AcAspm = 1, DcAspm = 2 };
        var gm = new WifiGameMode(new StateStore(tempDir), backend);
        gm.Enable(wifi);

        // Another app switches High Performance -> Balanced (e.g. "Siêu mát").
        var balanced = Guid.NewGuid();
        backend.AddPlan(balanced, acPower: 1, dcPower: 3, acAspm: 2, dcAspm: 2);
        backend.ActiveScheme = balanced;

        string? note = gm.EnsureApplied(wifi);
        StringAssert.Contains(note!, "Power plan vừa đổi");
        var b = backend.PlanOf(balanced);
        Assert.AreEqual(0u, b.AcPower);
        Assert.AreEqual(0u, b.DcPower);
        Assert.AreEqual(0u, b.AcAspm);
        Assert.AreEqual(0u, b.DcAspm);

        gm.Disable();
        Assert.AreEqual(balanced, backend.ActiveScheme, "WiFiFix must not reactivate the old plan");
        Assert.AreEqual(1u, b.AcPower);
        Assert.AreEqual(3u, b.DcPower);
        Assert.AreEqual(2u, b.AcAspm);
        Assert.AreEqual(2u, b.DcAspm);
        Assert.AreEqual(2u, backend.AcPower);
        Assert.AreEqual(3u, backend.DcPower);
        Assert.AreEqual(1u, backend.AcAspm);
        Assert.AreEqual(2u, backend.DcAspm);
    }

    [TestMethod]
    public void OverrideMidSession_IsReHeld_AndThatValueIsRestoredAtEnd()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id) { AcAspm = 1, DcAspm = 2 };
        var gm = new WifiGameMode(new StateStore(tempDir), backend);
        gm.Enable(wifi);

        backend.AcAspm = 2;
        string? note = gm.EnsureApplied(wifi);
        StringAssert.Contains(note!, "App khác vừa đổi PCIe ASPM");
        Assert.AreEqual(0u, backend.AcAspm, "Wi-Fi stays optimized for the rest of the session");

        gm.Disable();
        Assert.AreEqual(2u, backend.AcAspm, "the other app's value is what comes back");
        Assert.AreEqual(2u, backend.DcAspm);
    }

    [TestMethod]
    public void AlreadyOptimalAtStart_ThenChangedByAnotherApp_IsHeldAndHandedBack()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id) { AcPower = 0, DcPower = 0, AcAspm = 0, DcAspm = 0 };
        var gm = new WifiGameMode(new StateStore(tempDir), backend);
        gm.Enable(wifi);

        backend.AcAspm = 1;
        backend.AcPower = 2;
        gm.EnsureApplied(wifi);
        Assert.AreEqual(0u, backend.AcAspm);
        Assert.AreEqual(0u, backend.AcPower);

        gm.Disable();
        Assert.AreEqual(1u, backend.AcAspm);
        Assert.AreEqual(2u, backend.AcPower);
        Assert.AreEqual(0u, backend.DcAspm);
        Assert.AreEqual(0u, backend.DcPower);
    }

    [TestMethod]
    public void RepeatedOverrides_WiFiFixYields_NoEndlessTugOfWar()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id) { AcAspm = 1, DcAspm = 2 };
        var gm = new WifiGameMode(new StateStore(tempDir), backend);
        gm.Enable(wifi);

        string? last = null;
        for (int i = 0; i < WifiGameMode.MaxOverridesPerSession; i++)
        {
            backend.AcAspm = 2;
            last = gm.EnsureApplied(wifi);
        }
        StringAssert.Contains(last!, "nhường");
        Assert.AreEqual(2u, backend.AcAspm, "after yielding WiFiFix leaves the other app's value alone");

        backend.AcAspm = 1;
        Assert.IsNull(gm.EnsureApplied(wifi));
        Assert.AreEqual(1u, backend.AcAspm);

        gm.Disable();
        Assert.AreEqual(1u, backend.AcAspm);
        Assert.AreEqual(2u, backend.DcAspm);
    }

    [TestMethod]
    public void UnwritableSetting_IsNeverGuarded()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id) { AcAspm = 1, DcAspm = 2, AspmWriteReturnsFalse = true };
        var gm = new WifiGameMode(new StateStore(tempDir), backend);
        gm.Enable(wifi);

        backend.AspmWriteReturnsFalse = false;
        backend.AcAspm = 2;
        gm.EnsureApplied(wifi);
        Assert.AreEqual(2u, backend.AcAspm, "a setting WiFiFix could not take at Enable is not its to hold");
        gm.Disable();
    }

    [TestMethod]
    public void V11CrashBackup_WithoutGuards_RecoversWithTheSameRules()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id) { AcPower = 0, DcPower = 0, AcAspm = 1, DcAspm = 0 };
        var store = new StateStore(tempDir);
        // A v1.1 backup: legacy fields only. ASPM AC was changed by another app after WiFiFix (now 1).
        store.Save("wifi-gamemode.json", new WifiGameModeBackup(wifi.Id, wifi.Name, null, null,
            backend.PrimaryScheme, 2, 3, false, false, true, true, 1, 2, true));

        string? msg = new WifiGameMode(new StateStore(tempDir), backend).RecoverIfPending();
        Assert.IsNotNull(msg);
        Assert.AreEqual(2u, backend.AcPower);
        Assert.AreEqual(3u, backend.DcPower);
        Assert.AreEqual(1u, backend.AcAspm);
        Assert.AreEqual(2u, backend.DcAspm);
    }
}
