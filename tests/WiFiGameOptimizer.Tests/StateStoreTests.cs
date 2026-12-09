using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WiFiGameOptimizer.Tests;

[TestClass]
public sealed class StateStoreTests
{
    string? tempDir;

    [TestInitialize]
    public void Setup() => tempDir = TestPaths.CreateTempDir("statestore");

    [TestCleanup]
    public void Cleanup() => TestPaths.DeleteDirSafe(tempDir);

    [TestMethod]
    public void TypedCacheHit_AvoidsDiskReRead_AndHandlesNullAndMultiTypeSafety()
    {
        var store = new StateStore(tempDir);
        var settings = new OptimizerSettings { GameExecutable = "valorant.exe", ThrottleMbps = 5 };
        store.SaveSettings(settings);

        // Delete backing file to prove LoadSettings hits in-memory cache rather than disk.
        File.Delete(Path.Combine(tempDir!, "settings.json"));
        var cached = store.LoadSettings();
        Assert.AreEqual("valorant.exe", cached.GameExecutable);
        Assert.AreEqual(5, cached.ThrottleMbps);

        // Missing file caches null safely.
        Assert.IsNull(store.Load<NlaBackup>("absent.json"));
        File.WriteAllText(Path.Combine(tempDir!, "absent.json"), "{\"OriginalNlaValue\":\"1\"}", Encoding.UTF8);
        Assert.IsNull(store.Load<NlaBackup>("absent.json"), "Null cache hit should avoid disk read until invalidated by Save.");

        // Saving under a new type invalidates stale cached entries for the same filename.
        store.Save("poly.json", new NlaBackup("1"));
        Assert.AreEqual("1", store.Load<NlaBackup>("poly.json")?.OriginalNlaValue);

        store.Save("poly.json", new BgThrottleBackup(Array.Empty<BgThrottleRule>(), true));
        Assert.IsNull(store.Load<NlaBackup>("poly.json")?.OriginalNlaValue);
        Assert.IsTrue(store.Load<BgThrottleBackup>("poly.json")?.Active == true);
    }

    [TestMethod]
    public void LoadSettings_MigratesV10Flags_WithoutResettingV11Defaults()
    {
        File.WriteAllText(
            Path.Combine(tempDir!, "settings.json"),
            "{\"GameExecutable\":\"wwm.exe\",\"EnableNotifications\":false,\"MinimizeToTrayWhenActive\":false}",
            Encoding.UTF8);

        var loaded = new StateStore(tempDir).LoadSettings();
        Assert.AreEqual(NotificationMode.Off, loaded.NotifyMode);
        Assert.IsFalse(loaded.EnableNotifications);
        Assert.IsFalse(loaded.MinimizeToTrayAlways);

        // New v1.1 properties missing in v1.0 JSON must retain v1.1 defaults.
        Assert.IsTrue(loaded.AutoOptimizeOnGame);
        Assert.IsTrue(loaded.AutoOffWhenIdle);
        Assert.AreEqual(45, loaded.AutoOffDelaySeconds);
        Assert.IsTrue(loaded.BlockBackgroundDownloadsInSession);
        Assert.IsTrue(loaded.SoundAlertInFullscreen);
    }

    [TestMethod]
    public void SaveSettings_SynchronizesEnableNotifications_AndClampsAutoOffDelay()
    {
        var store = new StateStore(tempDir);
        store.SaveSettings(new OptimizerSettings
        {
            NotifyMode = NotificationMode.Off,
            EnableNotifications = true,
            AutoOffDelaySeconds = 5
        });

        var reloaded = new StateStore(tempDir).LoadSettings();
        Assert.IsFalse(reloaded.EnableNotifications);
        Assert.AreEqual(15, reloaded.AutoOffDelaySeconds);

        store.SaveSettings(reloaded with { NotifyMode = NotificationMode.ErrorsOnly, AutoOffDelaySeconds = 999 });
        var reloaded2 = new StateStore(tempDir).LoadSettings();
        Assert.IsTrue(reloaded2.EnableNotifications);
        Assert.AreEqual(300, reloaded2.AutoOffDelaySeconds);
    }

    [TestMethod]
    public void ParseGameExecutables_SplitsTrimsAndDeduplicatesCaseInsensitively()
    {
        var list = OptimizerSettings.ParseGameExecutables("  wwm.exe , ; valorant.exe;\r\nWWM.EXE\n  ,  ");
        Assert.AreEqual(2, list.Length);
        Assert.IsTrue(list.SequenceEqual(new[] { "wwm.exe", "valorant.exe" }));
        Assert.AreEqual(0, OptimizerSettings.ParseGameExecutables("  , ; ").Length);
    }
}
