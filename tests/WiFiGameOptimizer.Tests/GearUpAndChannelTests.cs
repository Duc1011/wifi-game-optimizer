using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WiFiGameOptimizer.Tests;

[TestClass]
public sealed class GearUpAndChannelTests
{
    [TestMethod]
    public void GearUpMonitor_FlagsLocalWifiLagWithoutMisreportingConnectionError()
    {
        var probe = new TestGearUpProbe();
        var mon = new GearUpMonitor(probe);

        probe.Snap = new(true, true, true, true, true, 4, 2, 0, 6, GatewayRttMs: 8);
        var ok = mon.Poll("wwm.exe");
        Assert.AreEqual(GearUpState.Boosting, ok.State);
        Assert.IsTrue(ok.GameRunning);
        Assert.IsFalse(ok.LocalWifiLag);

        // Single RTT spike > 40ms must not alarm yet.
        probe.Snap = new(true, true, true, true, true, 4, 2, 0, 6, GatewayRttMs: 72);
        var spike1 = mon.Poll("wwm.exe");
        Assert.AreEqual(GearUpState.Boosting, spike1.State);
        Assert.IsFalse(spike1.LocalWifiLag);

        // Second consecutive RTT > 40ms triggers LocalWifiLag warning while keeping Boosting.
        var spike2 = mon.Poll("wwm.exe");
        Assert.AreEqual(GearUpState.Boosting, spike2.State);
        Assert.IsTrue(spike2.LocalWifiLag);
        Assert.IsTrue(spike2.StateChanged);
        StringAssert.Contains(spike2.ShortText, "Wi-Fi nội bộ lag");
    }

    [TestMethod]
    public void TunnelStallTracker_EnforcesProxyVsKernelThresholds_AndResetsOnIo()
    {
        var proxyTracker = new TunnelStallTracker();
        Assert.IsFalse(proxyTracker.Update(true, 1000, localProxyEstablished: 1));
        Assert.IsFalse(proxyTracker.Update(true, 1000, localProxyEstablished: 1));
        Assert.IsFalse(proxyTracker.Update(true, 1000, localProxyEstablished: 1));
        Assert.IsTrue(proxyTracker.Update(true, 1000, localProxyEstablished: 1), "3 zero-I/O ticks in proxy mode should stall.");
        Assert.IsFalse(proxyTracker.Update(true, 1256, localProxyEstablished: 1), "Non-zero I/O delta must reset stall.");

        var kernelTracker = new TunnelStallTracker();
        Assert.IsFalse(kernelTracker.Update(true, 5000, localProxyEstablished: 0));
        for (int i = 0; i < 9; i++)
            Assert.IsFalse(kernelTracker.Update(true, 5000, localProxyEstablished: 0));
        Assert.IsTrue(kernelTracker.Update(true, 5000, localProxyEstablished: 0), "10 zero-I/O ticks in kernel-only mode should stall.");
    }

    [TestMethod]
    public void GearUpMonitor_TransitionsToConnectionErrorOnTunnelStallOrDriverStop()
    {
        var probe = new TestGearUpProbe();
        var mon = new GearUpMonitor(probe);

        probe.Snap = new(true, true, true, true, true, 4, 2, 0, 6, GatewayRttMs: 4, TunnelStalled: false);
        Assert.AreEqual(GearUpState.Boosting, mon.Poll("wwm.exe").State);

        probe.Snap = new(true, true, true, true, true, 4, 2, 0, 6, GatewayRttMs: 4, TunnelStalled: true);
        var stalled = mon.Poll("wwm.exe");
        Assert.AreEqual(GearUpState.ConnectionError, stalled.State);
        StringAssert.Contains(stalled.ShortText, "0 B/s");
    }

    [TestMethod]
    public void WifiChannelAdvisor_ParsesQbssAndWmm_AndScores160MhzOverlap()
    {
        var iesWithWmm = new byte[]
        {
            61, 2, 36, 1,
            192, 3, 2, 42, 0,
            11, 5, 3, 0, 204, 0, 0,
            221, 7, 0x00, 0x50, 0xF2, 0x02, 0x01, 0x01, 0x00
        };
        var parsed = WifiChannelAdvisor.ParseIes(iesWithWmm, "5 GHz");
        Assert.AreEqual(160, parsed.WidthMhz);
        Assert.AreEqual(80, parsed.QbssUtilPct);
        Assert.AreEqual(true, parsed.HasWmm);

        var iesNoWmm = new byte[] { 61, 2, 36, 1 };
        var parsedNoWmm = WifiChannelAdvisor.ParseIes(iesNoWmm, "5 GHz");
        Assert.AreEqual(false, parsedNoWmm.HasWmm);

        var bss = new[]
        {
            new WifiBss("MyAP", "AA1122334455", "5 GHz", 149, 5745, 80, -45, 95, "Wi-Fi 6", false, true, QbssUtilPct: 10, HasWmm: false),
            new WifiBss("Wide160", "BB1122334455", "5 GHz", 36, 5180, 160, -50, 88, "Wi-Fi 6", false, false, QbssUtilPct: 75, HasWmm: true)
        };
        var report = WifiChannelAdvisor.Analyze(bss, "AA1122334455", 149, "5 GHz", "Wi-Fi");
        var ch52 = report.Scores5Ghz.First(s => s.Channel == 52);
        var ch149 = report.Scores5Ghz.First(s => s.Channel == 149);

        Assert.AreEqual(1, ch52.OverlapAps, "Channel 36 at 160 MHz must overlap channel 52.");
        Assert.IsTrue(ch52.InterferenceScore > ch149.InterferenceScore);
        StringAssert.Contains(report.Detail, "WMM");
    }
}
