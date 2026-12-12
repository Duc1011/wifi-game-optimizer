using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WiFiGameOptimizer.Tests;

[TestClass]
public sealed class NotificationAndTrayLifecycleTests
{
    string? tempDir;

    [TestInitialize]
    public void Setup() => tempDir = TestPaths.CreateTempDir("notify");

    [TestCleanup]
    public void Cleanup() => TestPaths.DeleteDirSafe(tempDir);

    [TestMethod]
    public void NotificationService_RespectsModesCooldownFullscreenAndSafeDisposal()
    {
        var mode = NotificationMode.All;
        bool soundInFullscreen = false;
        bool isFullscreen = false;

        using var tray = new NotifyIcon { Icon = SystemIcons.Information, Visible = false };
        using var ns = new NotificationService(
            tray,
            SystemIcons.Information,
            () => mode,
            () => soundInFullscreen,
            defaultOnClick: null,
            isFullscreenOverride: () => isFullscreen);

        var t0 = DateTimeOffset.UtcNow;
        Assert.IsTrue(ns.TryRecordNotification("k", "m1", 20, t0));
        Assert.IsFalse(ns.TryRecordNotification("k", "m1", 20, t0.AddSeconds(5)));
        Assert.IsTrue(ns.TryRecordNotification("k", "m1", 20, t0.AddSeconds(21)));

        mode = NotificationMode.ErrorsOnly;
        Assert.IsFalse(ns.TryRecordNotification("i1", "info", 20, t0, ToolTipIcon.Info));
        Assert.IsTrue(ns.TryRecordNotification("w1", "warn", 20, t0, ToolTipIcon.Warning));
        Assert.IsTrue(ns.TryRecordNotification("e1", "err", 20, t0, ToolTipIcon.Error));

        mode = NotificationMode.Off;
        Assert.IsFalse(ns.TryRecordNotification("e2", "err", 20, t0, ToolTipIcon.Error));

        mode = NotificationMode.All;
        isFullscreen = true;
        bool clicked = false;
        Assert.IsTrue(ns.Notify("gearup_remind", "GearUP", "Click", ToolTipIcon.Info, 0, () => clicked = true));
        Assert.AreEqual("gearup_remind", ns.LastKey);
        Assert.IsTrue(ns.InvokeLastClick());
        Assert.IsTrue(clicked);

        ns.SetTrayHealth(TrayHealth.ActiveOk, "Active");
        tray.Visible = false;
        tray.Icon = null;
    }

    [TestMethod]
    public void MainForm_StartInTray_TriggersStartupInitializationWithoutShown()
    {
        Exception? threadError = null;
        bool startupInitialized = false;
        bool visibleDuringRun = true;
        string? formText = null;

        var sta = new Thread(() =>
        {
            try
            {
                var store = new StateStore(tempDir);
                using var form = new MainForm(store, smoke: false, startInTray: true);
                var startedAt = DateTime.UtcNow;
                using var checkTimer = new System.Windows.Forms.Timer { Interval = 50 };
                checkTimer.Tick += (_, _) =>
                {
                    bool timedOut = (DateTime.UtcNow - startedAt).TotalMilliseconds > 3500;
                    bool settled = form.IsStartupInitializedForTest &&
                        (DateTime.UtcNow - startedAt).TotalMilliseconds >= 350;
                    if (settled || timedOut)
                    {
                        checkTimer.Stop();
                        startupInitialized = form.IsStartupInitializedForTest;
                        visibleDuringRun = form.Visible;
                        formText = form.Text;
                        form.RequestGracefulExit();
                    }
                };
                checkTimer.Start();
                Application.Run(form);
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
        });

        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        Assert.IsTrue(sta.Join(TimeSpan.FromSeconds(10)), "MainForm --tray STA lifecycle did not exit in time.");

        if (threadError != null)
            Assert.Fail($"STA MainForm threw: {threadError}");

        Assert.IsTrue(startupInitialized, "MainForm --tray must run OnStartup initialization even when hidden.");
        Assert.IsFalse(visibleDuringRun, "MainForm --tray must remain hidden on initial startup.");
        StringAssert.Contains(formText, Program.AppVersion);
    }
}
