using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WiFiGameOptimizer.Tests;

[TestClass]
public sealed class GameQosAndThrottleTests
{
    string? tempDir;

    [TestInitialize]
    public void Setup() => tempDir = TestPaths.CreateTempDir("qosthrottle");

    [TestCleanup]
    public void Cleanup() => TestPaths.DeleteDirSafe(tempDir);

    [TestMethod]
    public async Task GameQos_ActiveStoreSkip_AndSyncActiveStatePreservesNlaUntilRemove()
    {
        var store = new StateStore(tempDir);
        var backend = new TestGameQosBackend { NlaValue = null };
        var qos = new GameQos(store, backend);

        await qos.Apply("wwm.exe", 46, "gearup_booster.exe");
        Assert.AreEqual(1, backend.CreateCount);
        Assert.AreEqual("1", backend.NlaValue);
        Assert.AreEqual("ActiveStore", qos.Current?.PolicyStore);

        // Second Apply while policy exists in ActiveStore must skip CreatePolicies.
        await qos.Apply("wwm.exe", 46, "gearup_booster.exe");
        Assert.AreEqual(1, backend.CreateCount);

        // Simulate reboot: ActiveStore policy gone from memory.
        backend.Policies.Clear();
        bool synced = await qos.SyncActiveState();
        Assert.IsTrue(synced);
        Assert.IsNull(qos.Current);
        Assert.IsNotNull(qos.PendingNla);
        Assert.IsNull(qos.PendingNla!.OriginalNlaValue);
        Assert.AreEqual("1", backend.NlaValue, "SyncActiveState must NOT wipe Do not use NLA across reboots.");

        // Explicit Remove() restores OriginalNlaValue and clears nla-backup.json.
        await qos.Remove();
        Assert.IsNull(backend.NlaValue);
        Assert.IsNull(qos.PendingNla);
    }

    [TestMethod]
    public async Task BackgroundThrottle_ExcludesAllConfiguredGamesAndGearUp_AndRestoresMeteredAndBits()
    {
        var parsed = BackgroundThrottleManager.ParseApps(
            "wwm.exe, valorant.exe, gearup_booster.exe, chrome.exe, steam.exe",
            3,
            new[] { "wwm.exe, valorant.exe" }).ToArray();
        Assert.AreEqual(2, parsed.Length);
        Assert.IsTrue(parsed.Select(p => p.Executable).SequenceEqual(new[] { "chrome.exe", "steam.exe" }));

        var store = new StateStore(tempDir);
        var backend = new TestBgThrottleBackend
        {
            CurrentCost = "Unrestricted",
            SuspendedBits = new[] { "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee" }
        };
        var throttle = new BackgroundThrottleManager(store, backend);

        int appliedCount = await throttle.ApplyForSession(
            parsed,
            new[] { "wwm.exe, valorant.exe" },
            blockBackgroundDownloads: true,
            profileName: "HomeWiFi");

        Assert.AreEqual(2, appliedCount);
        Assert.AreEqual("Fixed", backend.CurrentCost);
        Assert.AreEqual("HomeWiFi", throttle.Current?.MeteredProfileName);
        Assert.AreEqual("Unrestricted", throttle.Current?.OrigWifiCost);
        Assert.IsTrue(throttle.Current?.AppliedMetered == true);
        Assert.AreEqual(1, throttle.Current?.SuspendedBitsIds?.Length);

        await throttle.ClearSession();
        Assert.IsNull(throttle.Current);
        Assert.AreEqual("Unrestricted", backend.CurrentCost);
        Assert.AreEqual(1, backend.DisableSuppressionCount);
        Assert.AreEqual("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", backend.LastResumedBits?[0]);
    }

    [TestMethod]
    public async Task BackgroundThrottle_SavesDownloadStateBeforeWriteAndRetainsFailedRestore()
    {
        var store = new StateStore(tempDir);
        var job = Guid.NewGuid().ToString("D");
        var backend = new TestBgThrottleBackend { SuspendedBits = new[] { job }, ThrowOnDisableSuppression = true };
        var throttle = new BackgroundThrottleManager(store, backend);
        bool savedBeforeWrite = false;
        backend.OnEnableSuppression = () =>
        {
            var pending = new StateStore(tempDir).Load<BgThrottleBackup>(BackgroundThrottleManager.FileName);
            savedBeforeWrite = pending?.AppliedMetered == true && pending.OrigWifiCost == "Unrestricted"
                && pending.SuspendedBitsIds?.Single() == job;
            throw new InvalidOperationException("Simulated partially applied suppression");
        };

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => throttle.ApplyForSession(
            new[] { ("chrome.exe", 3) }, profileName: "Wi-Fi"));
        Assert.IsTrue(savedBeforeWrite);
        Assert.AreEqual(0, throttle.Current!.Rules.Length);
        Assert.AreEqual(job, throttle.Current.SuspendedBitsIds!.Single());
        Assert.AreEqual(1, backend.RemoveBatchCount);

        backend.ThrowOnDisableSuppression = false;
        await throttle.RecoverIfPending();
        Assert.AreEqual("Unrestricted", backend.CurrentCost);
        Assert.AreEqual(job, backend.LastResumedBits!.Single());
        Assert.AreEqual(1, backend.RemoveBatchCount);
        Assert.IsNull(throttle.Current);
    }

    [TestMethod]
    public void BackgroundThrottle_SessionEndingPreservesUnremovedPolicies()
    {
        var store = new StateStore(tempDir);
        var rule = new BgThrottleRule("WFR_Limit_chromeexe", "chrome.exe", 3);
        store.Save(BackgroundThrottleManager.FileName, new BgThrottleBackup(new[] { rule }, true));
        var throttle = new BackgroundThrottleManager(store, new TestBgThrottleBackend());

        throttle.RestoreMeteredSync();

        Assert.AreEqual(rule, throttle.Current!.Rules.Single());
        Assert.IsFalse(throttle.Current.Active);
    }

    [TestMethod]
    public void BuildCreateThrottleStatements_IncludesDscpAction8()
    {
        var stmts = WindowsBgThrottleBackend.BuildCreateThrottleStatements(
            new[] { new BgThrottleRule("WFR_Limit_chromeexe", "chrome.exe", 3) });
        Assert.IsTrue(stmts.Any(s => s.Contains("-DSCPAction 8")));
    }

    [TestMethod]
    public void BackgroundThrottle_ParseAppsAndBuildRules_Accept250And500MbpsAndClampAbove500()
    {
        var p250 = BackgroundThrottleManager.ParseApps("chrome.exe", 250).ToArray();
        Assert.AreEqual(1, p250.Length);
        Assert.AreEqual(250, p250[0].MbpsLimit);
        var r250 = BackgroundThrottleManager.BuildRules(p250);
        Assert.AreEqual(1, r250.Length);
        Assert.AreEqual(250, r250[0].MbpsLimit);

        var p500 = BackgroundThrottleManager.ParseApps("chrome.exe", 500).ToArray();
        Assert.AreEqual(1, p500.Length);
        Assert.AreEqual(500, p500[0].MbpsLimit);
        var r500 = BackgroundThrottleManager.BuildRules(p500);
        Assert.AreEqual(1, r500.Length);
        Assert.AreEqual(500, r500[0].MbpsLimit);

        var pClamped = BackgroundThrottleManager.ParseApps("chrome.exe", 750).ToArray();
        Assert.AreEqual(1, pClamped.Length);
        Assert.AreEqual(500, pClamped[0].MbpsLimit);
        var rClamped = BackgroundThrottleManager.BuildRules(pClamped);
        Assert.AreEqual(1, rClamped.Length);
        Assert.AreEqual(500, rClamped[0].MbpsLimit);

        var directRules = BackgroundThrottleManager.BuildRules(new[]
        {
            ("chrome.exe", 250),
            ("steam.exe", 500),
            ("opera.exe", 501)
        });
        Assert.AreEqual(2, directRules.Length);
        Assert.IsTrue(directRules.Select(r => (r.Executable, r.MbpsLimit)).SequenceEqual(new[]
        {
            ("chrome.exe", 250),
            ("steam.exe", 500)
        }));
    }
}
