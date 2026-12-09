using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WiFiGameOptimizer.Tests;

[TestClass]
public sealed class WifiGameModeTests
{
    string? tempDir;

    [TestInitialize]
    public void Setup() => tempDir = TestPaths.CreateTempDir("gamemode");

    [TestCleanup]
    public void Cleanup() => TestPaths.DeleteDirSafe(tempDir);

    static WifiAdapter MakeAdapter() =>
        new(Guid.NewGuid(), "Wi-Fi", "Realtek RTL8852BE", 12, "192.168.1.50", "192.168.1.1", 1201);

    [TestMethod]
    public void EnableDisableAndRecoverIfPending_ManagesPcieAspmAndWlanHandle()
    {
        var store = new StateStore(tempDir);
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id)
        {
            BackgroundScan = true,
            MediaStreaming = false,
            AcPower = 2,
            DcPower = 3,
            AcAspm = 1,
            DcAspm = 2
        };
        var gm = new WifiGameMode(store, backend);

        string msg = gm.Enable(wifi);
        StringAssert.Contains(msg, "PCIe ASPM = Off");
        Assert.AreEqual(0u, backend.AcAspm);
        Assert.AreEqual(0u, backend.DcAspm);
        Assert.IsFalse(backend.BackgroundScan!.Value);
        Assert.IsTrue(backend.MediaStreaming!.Value);
        Assert.IsTrue(backend.HandleOpen);
        Assert.IsTrue(gm.Pending?.AppliedPcieAspm == true);

        gm.Disable();
        Assert.AreEqual(1u, backend.AcAspm);
        Assert.AreEqual(2u, backend.DcAspm);
        Assert.IsTrue(backend.BackgroundScan!.Value);
        Assert.IsFalse(backend.MediaStreaming!.Value);
        Assert.IsFalse(backend.HandleOpen);
        Assert.IsNull(gm.Pending);

        // Re-enable then simulate crash recovery on fresh StateStore/WifiGameMode instance.
        gm.Enable(wifi);
        Assert.AreEqual(0u, backend.AcAspm);
        var recovered = new WifiGameMode(new StateStore(tempDir), backend).RecoverIfPending();
        Assert.IsNotNull(recovered);
        Assert.AreEqual(1u, backend.AcAspm);
        Assert.AreEqual(2u, backend.DcAspm);
        Assert.IsFalse(backend.HandleOpen);
    }

    [TestMethod]
    public void Enable_SkipsGracefullyWhenAspmUnsupported_AndSucceedsWhenAlreadyOptimal()
    {
        var store = new StateStore(tempDir);
        var wifi = MakeAdapter();
        var unsupported = new TestWifiRuntimeBackend(wifi.Id)
        {
            BackgroundScan = true,
            MediaStreaming = false,
            AcPower = 2,
            DcPower = 2,
            AspmSupported = true,
            AspmWriteReturnsFalse = true
        };
        var gm = new WifiGameMode(store, unsupported);
        gm.Enable(wifi);
        Assert.IsTrue(gm.Pending?.Active == true);
        Assert.IsFalse(gm.Pending!.AppliedPcieAspm);
        gm.Disable();

        // Already optimal including ASPM = 0/0.
        var optimal = new TestWifiRuntimeBackend(wifi.Id)
        {
            BackgroundScan = false,
            MediaStreaming = true,
            AcPower = 0,
            DcPower = 0,
            AcAspm = 0,
            DcAspm = 0
        };
        var gmOpt = new WifiGameMode(new StateStore(System.IO.Path.Combine(tempDir!, "gmopt")), optimal);
        string msg = gmOpt.Enable(wifi);
        StringAssert.Contains(msg, "PCIe ASPM đã ở Off");
        Assert.IsTrue(gmOpt.Pending?.Active == true);
        Assert.AreEqual(0, optimal.WlanWriteCount);
        gmOpt.Disable();
    }

    [TestMethod]
    public void EnsureApplied_ReopensHandleAndReapplies_WhenWlansvcRevertsFlags()
    {
        var store = new StateStore(tempDir);
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id)
        {
            BackgroundScan = true,
            MediaStreaming = false,
            AcPower = 2,
            DcPower = 2,
            AcAspm = 1,
            DcAspm = 2
        };
        var gm = new WifiGameMode(store, backend);
        gm.Enable(wifi);

        // Simulate sleep/reconnect reversion.
        backend.BackgroundScan = true;
        backend.MediaStreaming = false;
        backend.AcAspm = 1;
        int prevRelease = backend.ReleaseCount;

        string? note = gm.EnsureApplied(wifi);
        Assert.IsNotNull(note);
        Assert.IsTrue(backend.ReleaseCount > prevRelease);
        Assert.IsFalse(backend.BackgroundScan!.Value);
        Assert.IsTrue(backend.MediaStreaming!.Value);
        Assert.AreEqual(0u, backend.AcAspm);
        Assert.IsTrue(backend.HandleOpen);
    }

    [TestMethod]
    public void Enable_RollsBackAllChanges_WhenPowerVerifyFails()
    {
        var store = new StateStore(tempDir);
        var wifi = MakeAdapter();
        var backend = new TestWifiRuntimeBackend(wifi.Id) { FailPowerVerify = true };
        var gm = new WifiGameMode(store, backend);

        Assert.ThrowsException<InvalidOperationException>(() => gm.Enable(wifi));
        Assert.IsTrue(backend.BackgroundScan!.Value);
        Assert.IsFalse(backend.MediaStreaming!.Value);
        Assert.IsFalse(backend.HandleOpen);
        Assert.IsNull(gm.Pending);
    }
}
