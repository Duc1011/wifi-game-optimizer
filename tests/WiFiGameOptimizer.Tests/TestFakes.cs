using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace WiFiGameOptimizer.Tests;

internal static class TestPaths
{
    public static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"wgo-test-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    public static void DeleteDirSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        try { Directory.Delete(path, recursive: true); }
        catch { }
    }
}

internal sealed class TestWifiRuntimeBackend(Guid adapter) : IWifiRuntimeBackend
{
    public bool? BackgroundScan { get; set; } = true;
    public bool? MediaStreaming { get; set; } = false;
    public uint AcPower { get; set; } = 2;
    public uint DcPower { get; set; } = 3;
    public uint AcAspm { get; set; } = 1;
    public uint DcAspm { get; set; } = 2;
    public bool AspmSupported { get; set; } = true;
    public bool AspmWriteReturnsFalse { get; set; }
    public bool FailPowerVerify { get; set; }
    public bool HandleOpen { get; private set; }
    public int ReleaseCount { get; private set; }
    public int WlanWriteCount { get; private set; }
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
        WlanWriteCount++;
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
        if (!AspmSupported || AspmWriteReturnsFalse || s != scheme) return false;
        AcAspm = ac;
        DcAspm = dc;
        return true;
    }
}

internal sealed class TestNicBackend : INicPropertyBackend
{
    readonly Guid adapter;
    readonly NicProperty[] template;
    public Dictionary<string, string> Props { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool GatewayReachable { get; set; } = true;
    public int WriteCount { get; set; }
    public bool ThrowOnWrite { get; set; }
    public bool RscSupported { get; set; } = true;
    public bool ThrowNotSupportedOnRscWrite { get; set; }
    public bool RscIpv4 { get; set; } = true;
    public bool RscIpv6 { get; set; } = true;
    public int RscWriteCount { get; set; }

    public TestNicBackend(Guid adapter, NicProperty[]? template = null)
    {
        this.adapter = adapter;
        this.template = template ?? CreateDefaultRtlProps();
        foreach (var p in this.template) Props[p.Keyword] = p.CurrentValue;
    }

    public static NicProperty[] CreateDefaultRtlProps() =>
    [
        new NicProperty("LpsEn", "Leisure Power Save", "2", "Auto", new() { ["0"] = "Low", ["2"] = "Auto" }),
        new NicProperty("PreferBand", "Preferred Band", "2", "3. 5G first", new() { ["1"] = "2.4G", ["2"] = "3. 5G first" }),
        new NicProperty("RegRoamLevel", "Roaming Aggressiveness", "3", "4. Medium", new() { ["1"] = "2. Lowest", ["3"] = "4. Medium" }),
        new NicProperty("MCCSup", "Multi-Channel Concurrent", "1", "Enabled", new() { ["0"] = "Disabled", ["1"] = "Enabled" })
    ];

    public NicProperty[] ReadProperties(Guid id) => id != adapter ? Array.Empty<NicProperty>()
        : template.Select(p => p with
        {
            CurrentValue = Props[p.Keyword],
            CurrentDisplay = p.Options.TryGetValue(Props[p.Keyword], out var d) ? d : Props[p.Keyword]
        }).ToArray();

    public Task WriteProperties(Guid id, Dictionary<string, string> values)
    {
        if (id != adapter) throw new InvalidOperationException("Wrong adapter");
        if (ThrowOnWrite) throw new InvalidOperationException("Simulated pre-write failure");
        WriteCount++;
        foreach (var (k, v) in values) Props[k] = v;
        return Task.CompletedTask;
    }

    public Task<bool> VerifyGatewayReachable(Guid id, string gateway, int timeoutSeconds) =>
        Task.FromResult(GatewayReachable);

    public NicRscState? ReadRscState(Guid adapterId) =>
        adapterId == adapter && RscSupported ? new NicRscState(RscIpv4, RscIpv6) : null;

    public Task WriteRscState(Guid adapterId, bool ipv4, bool ipv6)
    {
        if (adapterId != adapter) throw new InvalidOperationException("Wrong adapter");
        if (!RscSupported || ThrowNotSupportedOnRscWrite)
            throw new NotSupportedException("RSC not supported");
        RscWriteCount++;
        RscIpv4 = ipv4;
        RscIpv6 = ipv6;
        return Task.CompletedTask;
    }
}

internal sealed class TestGameQosBackend : IGameQosBackend
{
    public Dictionary<string, (string Store, int Dscp)> Policies { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? NlaValue { get; set; }
    public bool ThrowOnCreate { get; set; }
    public int CreateCount { get; private set; }
    public int RemoveCount { get; private set; }

    public Task<string> CreatePolicies((string PolicyName, string Executable)[] entries, int dscp)
    {
        if (ThrowOnCreate) throw new InvalidOperationException("Simulated QoS error");
        CreateCount++;
        foreach (var (policyName, _) in entries)
            Policies[policyName] = ("ActiveStore", dscp);
        return Task.FromResult("ActiveStore");
    }

    public Task RemovePolicies(string[] policyNames, string policyStore)
    {
        RemoveCount++;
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

internal sealed class TestBgThrottleBackend : IBgThrottleBackend
{
    public Dictionary<string, long> Policies { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int CreateBatchCount { get; private set; }
    public int RemoveBatchCount { get; private set; }
    public string? CurrentCost { get; set; } = "Unrestricted";
    public string[] SuspendedBits { get; set; } = Array.Empty<string>();
    public string[]? LastResumedBits { get; private set; }
    public int EnableSuppressionCount { get; private set; }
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

    public Task<(string? OrigCost, string[] SuspendedBits)> EnableDownloadSuppression(string? profileName)
    {
        EnableSuppressionCount++;
        string? orig = CurrentCost;
        if (!string.IsNullOrWhiteSpace(orig) && !string.Equals(orig, "Fixed", StringComparison.OrdinalIgnoreCase))
            CurrentCost = "Fixed";
        else
            orig = null;
        return Task.FromResult((orig, SuspendedBits));
    }

    public Task DisableDownloadSuppression(string? profileName, string? origCost, string[]? suspendedBits)
    {
        DisableSuppressionCount++;
        if (!string.IsNullOrWhiteSpace(origCost))
            CurrentCost = origCost;
        LastResumedBits = suspendedBits;
        return Task.CompletedTask;
    }
}

internal sealed class TestGearUpProbe : IGearUpProbe
{
    public GearUpProbeSnapshot Snap { get; set; } = new(false, false, false, true, true, 0, 0, 0, 0);
    public bool? LastPingGatewayArg { get; private set; }

    public GearUpProbeSnapshot Probe(string gameExecutable) => Snap;

    public GearUpProbeSnapshot Probe(string gameExecutable, bool pingGateway)
    {
        LastPingGatewayArg = pingGateway;
        return Snap;
    }
}
