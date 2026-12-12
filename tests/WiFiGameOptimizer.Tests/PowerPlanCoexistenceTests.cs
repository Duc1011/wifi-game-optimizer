using System;
using System.Linq;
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
    public void Enable_AndWatchdog_SaveEachPlanBeforeWritingIt()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id);
        var store = new StateStore(tempDir);
        var gm = new WifiGameMode(store, backend);
        PowerGuard? savedAtWrite = null;
        backend.BeforeWifiPowerWrite = scheme =>
        {
            var onDisk = new StateStore(tempDir).Load<WifiGameModeBackup>("wifi-gamemode.json");
            savedAtWrite = onDisk?.Guards?.SingleOrDefault(g => g.Kind == PowerKind.WifiPower && g.Scheme == scheme);
        };

        gm.Enable(wifi);
        Assert.AreEqual(new PowerGuard(backend.PrimaryScheme, PowerKind.WifiPower, 2, 3, Applied: true), savedAtWrite);

        var newPlan = Guid.NewGuid();
        var values = backend.AddPlan(newPlan, 1, 3, 2, 2);
        backend.ActiveScheme = newPlan;
        gm.EnsureApplied(null); // The power plan remains guarded during a temporary Wi-Fi disconnect.

        Assert.AreEqual(new PowerGuard(newPlan, PowerKind.WifiPower, 1, 3, Applied: true), savedAtWrite);
        Assert.AreEqual(0u, values.AcPower);
        Assert.AreEqual(0u, values.DcPower);
    }

    [TestMethod]
    public void PartialPowerWrite_IsRolledBackBeforeOtherSessionTweaksContinue()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id) { FailWifiAfterAcWriteOnce = true };
        var gm = new WifiGameMode(new StateStore(tempDir), backend);

        gm.Enable(wifi);

        Assert.AreEqual(2u, backend.AcPower, "AC may change even if the pair write fails.");
        Assert.AreEqual(3u, backend.DcPower);
        Assert.AreEqual(0u, backend.AcAspm, "Other session settings should still apply.");
    }

    [TestMethod]
    public void WatchdogPartialPowerWriteOnNewPlan_RestoresBeforeYielding()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id);
        var gm = new WifiGameMode(new StateStore(tempDir), backend);
        gm.Enable(wifi);
        var newPlan = Guid.NewGuid();
        var values = backend.AddPlan(newPlan, 1, 3, 2, 2);
        backend.ActiveScheme = newPlan;
        backend.FailWifiAfterAcWriteOnce = true;

        gm.EnsureApplied(wifi);

        Assert.AreEqual(1u, values.AcPower);
        Assert.AreEqual(3u, values.DcPower);
        Assert.AreEqual(0u, values.AcAspm);
        Assert.IsTrue(gm.Pending!.Guards!.Single(g => g.Scheme == newPlan && g.Kind == PowerKind.WifiPower).Yielded);
    }

    [TestMethod]
    public void FailedRestore_RetainsPendingPlanAndCanBeRetriedAfterRestart()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id);
        var gm = new WifiGameMode(new StateStore(tempDir), backend);
        gm.Enable(wifi);
        backend.AspmWriteReturnsFalse = true;

        StringAssert.Contains(gm.Disable(), "vẫn giữ bản sao lưu");
        Assert.AreEqual(0u, backend.AcAspm);
        Assert.IsFalse(gm.Pending!.Active);
        Assert.AreEqual(PowerKind.PcieAspm, gm.Pending!.Guards!.Single().Kind);

        backend.AspmWriteReturnsFalse = false;
        var restarted = new WifiGameMode(new StateStore(tempDir), backend);
        restarted.RecoverIfPending();
        Assert.AreEqual(1u, backend.AcAspm);
        Assert.AreEqual(2u, backend.DcAspm);
        Assert.IsNull(restarted.Pending);
    }

    [TestMethod]
    public void FailedPowerRefresh_ReattemptsActivationEvenWhenStoredIndicesAlreadyMatch()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id);
        var gm = new WifiGameMode(new StateStore(tempDir), backend);
        gm.Enable(wifi);
        backend.FailWifiAfterBothWritesOnce = true;
        gm.Disable();
        Assert.AreEqual(2u, backend.AcPower);
        Assert.AreEqual(3u, backend.DcPower);
        Assert.IsTrue(gm.Pending!.Guards!.Single().RestoreAttempted);

        new WifiGameMode(new StateStore(tempDir), backend).RecoverIfPending();

        Assert.AreEqual(1, backend.RefreshPowerCalls);
        Assert.IsNull(new WifiGameMode(new StateStore(tempDir), backend).Pending);
    }

    [TestMethod]
    public void DeletedOldPlan_DoesNotLeaveAnUnrecoverableBackup()
    {
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id);
        var gm = new WifiGameMode(new StateStore(tempDir), backend);
        gm.Enable(wifi);
        var newPlan = Guid.NewGuid();
        backend.AddPlan(newPlan, 1, 3, 2, 2);
        backend.ActiveScheme = newPlan;
        backend.RemovePlan(backend.PrimaryScheme);

        gm.EnsureApplied(wifi);
        gm.Disable();

        Assert.IsNull(gm.Pending);
        Assert.AreEqual(newPlan, backend.ActiveScheme);
        Assert.AreEqual(1u, backend.PlanOf(newPlan).AcPower);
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
