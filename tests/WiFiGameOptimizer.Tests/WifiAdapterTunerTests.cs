using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WiFiGameOptimizer.Tests;

[TestClass]
public sealed class WifiAdapterTunerTests
{
    string? tempDir;

    [TestInitialize]
    public void Setup() => tempDir = TestPaths.CreateTempDir("nictuner");

    [TestCleanup]
    public void Cleanup() => TestPaths.DeleteDirSafe(tempDir);

    static WifiAdapter MakeAdapter() =>
        new(Guid.NewGuid(), "Wi-Fi", "Realtek RTL8852BE", 12, "192.168.1.50", "192.168.1.1", 1201);

    [TestMethod]
    public async Task ApplyAndRestore_BackupsAndRestoresWdiRscState()
    {
        var store = new StateStore(tempDir);
        var wifi = MakeAdapter();
        var backend = new TestNicBackend(wifi.Id) { RscSupported = true, RscIpv4 = true, RscIpv6 = true };
        var tuner = new WifiAdapterTuner(store, backend);

        var recs = WifiAdapterTuner.Recommend(backend.ReadProperties(wifi.Id));
        int changed = await tuner.Apply(wifi, recs);

        Assert.IsTrue(changed >= 4);
        Assert.IsFalse(backend.RscIpv4);
        Assert.IsFalse(backend.RscIpv6);
        Assert.IsTrue(tuner.Backup?.AppliedRsc == true);
        Assert.AreEqual(true, tuner.Backup?.OrigRscIPv4);
        Assert.AreEqual(true, tuner.Backup?.OrigRscIPv6);

        await tuner.Restore();
        Assert.IsTrue(backend.RscIpv4);
        Assert.IsTrue(backend.RscIpv6);
        Assert.AreEqual("2", backend.Props["LpsEn"]);
        Assert.IsNull(tuner.Backup);
    }

    [TestMethod]
    public async Task Apply_SkipsRscGracefully_WhenReadIsNullOrWriteNotSupported()
    {
        var wifi = MakeAdapter();
        var backendNullRsc = new TestNicBackend(wifi.Id) { RscSupported = false };
        var tuner1 = new WifiAdapterTuner(new StateStore(tempDir), backendNullRsc);
        var recs = WifiAdapterTuner.Recommend(backendNullRsc.ReadProperties(wifi.Id));

        int changed1 = await tuner1.Apply(wifi, recs);
        Assert.AreEqual(3, changed1);
        Assert.IsFalse(tuner1.Backup!.AppliedRsc);

        var backendThrowNotSup = new TestNicBackend(wifi.Id)
        {
            RscSupported = true,
            ThrowNotSupportedOnRscWrite = true
        };
        var tuner2 = new WifiAdapterTuner(new StateStore(System.IO.Path.Combine(tempDir!, "nic2")), backendThrowNotSup);
        int changed2 = await tuner2.Apply(wifi, WifiAdapterTuner.Recommend(backendThrowNotSup.ReadProperties(wifi.Id)));
        Assert.AreEqual(3, changed2);
        Assert.IsFalse(tuner2.Backup!.AppliedRsc);
    }

    [TestMethod]
    public async Task Apply_RollsBackAfterAPartialDriverWrite()
    {
        var wifi = MakeAdapter();
        var backend = new TestNicBackend(wifi.Id) { ThrowAfterFirstProperty = true };
        var tuner = new WifiAdapterTuner(new StateStore(tempDir), backend);
        var originals = backend.ReadProperties(wifi.Id);

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => tuner.Apply(wifi, WifiAdapterTuner.Recommend(originals)));

        Assert.AreEqual(2, backend.WriteCount);
        foreach (var prop in originals) Assert.AreEqual(prop.CurrentValue, backend.Props[prop.Keyword]);
        Assert.IsNull(tuner.Backup);
    }

    [TestMethod]
    public async Task Apply_DoesNotReplaceTheBackupOwnedByADifferentAdapter()
    {
        var original = MakeAdapter();
        var next = MakeAdapter();
        var store = new StateStore(tempDir);
        var originalBackend = new TestNicBackend(original.Id);
        var originalTuner = new WifiAdapterTuner(store, originalBackend);
        await originalTuner.Apply(original, WifiAdapterTuner.Recommend(originalBackend.ReadProperties(original.Id)));
        var backend = new TestNicBackend(next.Id);
        var tuner = new WifiAdapterTuner(store, backend);

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            tuner.Apply(next, WifiAdapterTuner.Recommend(backend.ReadProperties(next.Id))));
        Assert.AreEqual(0, backend.WriteCount);
        Assert.AreEqual(original.Id, tuner.Backup!.AdapterId);
    }

    [TestMethod]
    public async Task Restore_RetriesOnlyTheRscPartAfterRestoringDriverProperties()
    {
        var wifi = MakeAdapter();
        var backend = new TestNicBackend(wifi.Id);
        var tuner = new WifiAdapterTuner(new StateStore(tempDir), backend);
        await tuner.Apply(wifi, WifiAdapterTuner.Recommend(backend.ReadProperties(wifi.Id)));
        backend.ThrowNotSupportedOnRscWrite = true;

        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => tuner.Restore());
        Assert.AreEqual(0, tuner.Backup!.OriginalValues.Count);
        Assert.IsTrue(tuner.Backup.AppliedRsc);
        backend.Props["LpsEn"] = "4";
        backend.ThrowNotSupportedOnRscWrite = false;

        await tuner.Restore();
        Assert.AreEqual("4", backend.Props["LpsEn"]);
        Assert.IsTrue(backend.RscIpv4);
        Assert.IsNull(tuner.Backup);
    }

    [TestMethod]
    public async Task Apply_PreservesPreviousBackup_WhenExceptionOccursBeforeWriting()
    {
        var store = new StateStore(tempDir);
        var wifi = MakeAdapter();
        var backend = new TestNicBackend(wifi.Id);
        var tuner = new WifiAdapterTuner(store, backend);

        await tuner.Apply(wifi, WifiAdapterTuner.Recommend(backend.ReadProperties(wifi.Id)));
        Assert.IsNotNull(tuner.Backup);
        string savedOrigLps = tuner.Backup!.OriginalValues["LpsEn"];

        // Simulate property drift + pre-write failure (!wroteProps && !wroteRsc).
        backend.Props["LpsEn"] = "2";
        backend.ThrowOnWrite = true;

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            tuner.Apply(wifi, WifiAdapterTuner.Recommend(backend.ReadProperties(wifi.Id))));

        Assert.IsNotNull(tuner.Backup, "Existing nic-backup.json must NOT be wiped on !wrote.");
        Assert.IsTrue(tuner.Backup!.Verified);
        Assert.AreEqual(savedOrigLps, tuner.Backup.OriginalValues["LpsEn"]);
    }

    [TestMethod]
    public void Recommend_SupportsMediaTekQualcommAndBroadcomProperties()
    {
        var props = new[]
        {
            new NicProperty("UapsdCapable", "U-APSD Support", "1", "Enabled", new() { ["0"] = "Disabled", ["1"] = "Enabled" }),
            new NicProperty("RoamingAggressiveness", "Roaming Aggressiveness", "3", "Medium", new() { ["1"] = "Lowest", ["3"] = "Medium" }),
            new NicProperty("PowerSaveMode", "Power Save Mode", "1", "Normal", new() { ["0"] = "Off", ["1"] = "Normal" }),
            new NicProperty("DynamicMimoPowerSave", "Dynamic MIMO Power Save", "1", "Enabled", new() { ["0"] = "Disabled", ["1"] = "Enabled" }),
            new NicProperty("D0PacketCoalescing", "D0 Packet Coalescing", "1", "Enabled", new() { ["0"] = "Disabled", ["1"] = "Enabled" }),
            new NicProperty("MinimumPowerConsumption", "Minimum Power Consumption", "1", "Enabled", new() { ["0"] = "Disabled", ["1"] = "Enabled" }),
            new NicProperty("BandPreference", "Band Preference", "0", "Auto", new() { ["0"] = "Auto", ["2"] = "Prefer 5GHz" })
        };

        var recs = WifiAdapterTuner.Recommend(props);
        Assert.AreEqual(7, recs.Length);
        Assert.AreEqual(7, recs.Count(r => !r.AlreadyOptimal));
    }
}
