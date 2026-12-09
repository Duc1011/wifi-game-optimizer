using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace WiFiGameOptimizer;

record WifiGameModeBackup(Guid AdapterId, string AdapterName, bool? OrigBackgroundScan, bool? OrigMediaStreaming,
    Guid? PowerScheme, uint? OrigAcWifiPower, uint? OrigDcWifiPower, bool AppliedBackgroundScan,
    bool AppliedMediaStreaming, bool AppliedPowerPlan, bool Active,
    uint? OrigAcPcieAspm = null, uint? OrigDcPcieAspm = null, bool AppliedPcieAspm = false);

record WifiGameModeStatus(bool Active, bool? BackgroundScanEnabled, bool? MediaStreamingMode,
    uint? AcWifiPowerIndex, uint? DcWifiPowerIndex, string Summary);

interface IWifiRuntimeBackend
{
    bool? ReadWlanBool(Guid adapter, int opcode, out uint error);
    uint WriteWlanBool(Guid adapter, int opcode, bool value);
    void ReleaseSessionHandle();
    (Guid Scheme, uint Ac, uint Dc)? ReadWifiPowerPlan();
    bool WriteWifiPowerPlan(Guid scheme, uint ac, uint dc);
    (Guid Scheme, uint Ac, uint Dc)? ReadPcieAspm() => null;
    bool WritePcieAspm(Guid scheme, uint ac, uint dc) => false;
}

sealed class WifiGameMode
{
    public const int OpcodeBackgroundScan = 2;
    public const int OpcodeMediaStreaming = 3;
    const string FileName = "wifi-gamemode.json";
    const uint ErrorNotSupported = 50;
    const uint ErrorInvalidParam = 87;

    readonly StateStore store;
    readonly IWifiRuntimeBackend backend;

    public WifiGameMode(StateStore store, IWifiRuntimeBackend backend)
    {
        this.store = store;
        this.backend = backend;
    }

    public WifiGameModeBackup? Pending => store.Load<WifiGameModeBackup>(FileName);

    public WifiGameModeStatus ReadStatus(WifiAdapter? wifi)
    {
        bool? bgScan = wifi != null ? backend.ReadWlanBool(wifi.Id, OpcodeBackgroundScan, out _) : null;
        bool? media = wifi != null ? backend.ReadWlanBool(wifi.Id, OpcodeMediaStreaming, out _) : null;
        var power = backend.ReadWifiPowerPlan();
        var aspm = backend.ReadPcieAspm();
        bool active = Pending?.Active == true;
        var parts = new List<string>();
        if (bgScan.HasValue) parts.Add($"Quét nền: {(bgScan.Value ? "Bật" : "Đã tắt")}");
        if (media.HasValue) parts.Add($"Media Streaming: {(media.Value ? "Bật" : "Tắt")}");
        if (power is { } p) parts.Add($"Power: {PowerLabel(p.Ac)}/{PowerLabel(p.Dc)}");
        if (aspm is { } a) parts.Add($"ASPM: {AspmLabel(a.Ac)}/{AspmLabel(a.Dc)}");
        string summary = parts.Count == 0 ? "Chưa đọc được trạng thái Wi-Fi runtime." : string.Join(" · ", parts);
        return new(active, bgScan, media, power?.Ac, power?.Dc, summary);
    }

    public static string PowerLabel(uint index) => index switch
    {
        0 => "Max Perf",
        1 => "Low Save",
        2 => "Med Save",
        3 => "Max Save",
        _ => index.ToString()
    };

    public static string AspmLabel(uint index) => index switch
    {
        0 => "Off",
        1 => "Med Save",
        2 => "Max Save",
        _ => index.ToString()
    };

    public string Enable(WifiAdapter wifi)
    {
        if (Pending is { Active: true })
            return "Wi-Fi Game Mode đang bật.";

        bool? origBg = backend.ReadWlanBool(wifi.Id, OpcodeBackgroundScan, out uint bgReadErr);
        bool? origMedia = backend.ReadWlanBool(wifi.Id, OpcodeMediaStreaming, out uint mediaReadErr);
        var power = backend.ReadWifiPowerPlan();
        var aspm = backend.ReadPcieAspm();

        var backup = new WifiGameModeBackup(wifi.Id, wifi.Name, origBg, origMedia,
            power?.Scheme ?? aspm?.Scheme, power?.Ac, power?.Dc, false, false, false, false,
            aspm?.Ac, aspm?.Dc, false);
        store.Save(FileName, backup);

        var notes = new List<string>();
        bool appliedBg = false, appliedMedia = false, appliedPower = false, appliedAspm = false;
        uint lastWlanErr = 0;

        try
        {
            if (origBg.HasValue)
            {
                if (!origBg.Value) notes.Add("Quét nền đã tắt sẵn");
                else
                {
                    uint err = backend.WriteWlanBool(wifi.Id, OpcodeBackgroundScan, false);
                    if (err == 0 && backend.ReadWlanBool(wifi.Id, OpcodeBackgroundScan, out _) == false)
                    {
                        appliedBg = true;
                        notes.Add("Đã tắt quét nền");
                    }
                    else if (err is ErrorNotSupported or ErrorInvalidParam) notes.Add("Driver không hỗ trợ tắt quét nền");
                    else { lastWlanErr = err; if (err != 0) notes.Add($"Tắt quét nền lỗi ({err})"); }
                }
            }
            else if (bgReadErr != 0) notes.Add($"Quét nền N/A ({bgReadErr})");

            if (origMedia.HasValue)
            {
                if (origMedia.Value) notes.Add("Media Streaming đã bật sẵn");
                else
                {
                    uint err = backend.WriteWlanBool(wifi.Id, OpcodeMediaStreaming, true);
                    if (err == 0 && backend.ReadWlanBool(wifi.Id, OpcodeMediaStreaming, out _) == true)
                    {
                        appliedMedia = true;
                        notes.Add("Đã bật Media Streaming");
                    }
                    else if (err is ErrorNotSupported or ErrorInvalidParam) notes.Add("Driver không hỗ trợ Media Streaming");
                    else { lastWlanErr = err; if (err != 0) notes.Add($"Media Streaming lỗi ({err})"); }
                }
            }
            else if (mediaReadErr != 0) notes.Add($"Media Streaming N/A ({mediaReadErr})");

            if (power is { } p)
            {
                if (p.Ac == 0 && p.Dc == 0) notes.Add("Power Wi-Fi đã ở Max Perf");
                else if (backend.WriteWifiPowerPlan(p.Scheme, 0, 0))
                {
                    var verified = backend.ReadWifiPowerPlan();
                    if (verified is { Ac: 0, Dc: 0 })
                    {
                        appliedPower = true;
                        notes.Add("Power Wi-Fi = Max Perf");
                    }
                    else throw new InvalidOperationException("Không xác minh được Power Plan Wi-Fi sau khi đổi.");
                }
                else notes.Add("Không ghi được Power Plan Wi-Fi");
            }

            if (aspm is { } a)
            {
                if (a.Ac == 0 && a.Dc == 0) notes.Add("PCIe ASPM đã ở Off");
                else if (backend.WritePcieAspm(a.Scheme, 0, 0))
                {
                    var verified = backend.ReadPcieAspm();
                    if (verified is { Ac: 0, Dc: 0 })
                    {
                        appliedAspm = true;
                        notes.Add("PCIe ASPM = Off");
                    }
                    else
                    {
                        backend.WritePcieAspm(a.Scheme, a.Ac, a.Dc);
                        notes.Add("PCIe ASPM không giữ được Off");
                    }
                }
                else notes.Add("PCIe ASPM không hỗ trợ/bị khóa");
            }

            bool alreadyOptimal = origBg == false && origMedia == true &&
                (power == null || power.Value is { Ac: 0, Dc: 0 }) &&
                (aspm == null || aspm.Value is { Ac: 0, Dc: 0 });
            if (!appliedBg && !appliedMedia && !appliedPower && !appliedAspm && !alreadyOptimal)
            {
                string detail = lastWlanErr == 5 ? "Cần quyền Quản trị (Administrator)." : string.Join(" · ", notes);
                throw new InvalidOperationException("Không bật được Wi-Fi Game Mode: " + detail);
            }

            backup = backup with
            {
                AppliedBackgroundScan = appliedBg,
                AppliedMediaStreaming = appliedMedia,
                AppliedPowerPlan = appliedPower,
                AppliedPcieAspm = appliedAspm,
                Active = true
            };
            store.Save(FileName, backup);
            return string.Join(" · ", notes);
        }
        catch
        {
            var rollback = backup with
            {
                AppliedBackgroundScan = appliedBg,
                AppliedMediaStreaming = appliedMedia,
                AppliedPowerPlan = appliedPower,
                AppliedPcieAspm = appliedAspm
            };
            RestoreSnapshot(rollback);
            backend.ReleaseSessionHandle();
            store.Save<WifiGameModeBackup?>(FileName, null);
            throw;
        }
    }

    public string? EnsureApplied(WifiAdapter wifi)
    {
        var b = Pending;
        if (b is not { Active: true }) return null;

        var reapplied = new List<string>();
        if (b.AdapterId == wifi.Id)
        {
            bool needBg = b.AppliedBackgroundScan && backend.ReadWlanBool(wifi.Id, OpcodeBackgroundScan, out _) != false;
            bool needMedia = b.AppliedMediaStreaming && backend.ReadWlanBool(wifi.Id, OpcodeMediaStreaming, out _) != true;
            if (needBg || needMedia)
            {
                backend.ReleaseSessionHandle();
                if (b.AppliedBackgroundScan)
                {
                    if (backend.WriteWlanBool(wifi.Id, OpcodeBackgroundScan, false) == 0)
                        reapplied.Add("Quét nền");
                }
                if (b.AppliedMediaStreaming)
                {
                    if (backend.WriteWlanBool(wifi.Id, OpcodeMediaStreaming, true) == 0)
                        reapplied.Add("Media Streaming");
                }
            }
        }

        if (b.AppliedPowerPlan && b.PowerScheme is { } scheme)
        {
            var p = backend.ReadWifiPowerPlan();
            if (p is { } cur && (cur.Ac != 0 || cur.Dc != 0))
            {
                Guid targetScheme = cur.Scheme == scheme ? scheme : cur.Scheme;
                if (backend.WriteWifiPowerPlan(targetScheme, 0, 0))
                    reapplied.Add("Power Wi-Fi");
            }
        }

        if (b.AppliedPcieAspm && b.PowerScheme is { } aspmScheme)
        {
            var a = backend.ReadPcieAspm();
            if (a is { } cur && (cur.Ac != 0 || cur.Dc != 0))
            {
                Guid targetScheme = cur.Scheme == aspmScheme ? aspmScheme : cur.Scheme;
                if (backend.WritePcieAspm(targetScheme, 0, 0))
                    reapplied.Add("PCIe ASPM");
            }
        }

        return reapplied.Count == 0 ? null : "Đã khôi phục handle Wi-Fi Game Mode: " + string.Join(" · ", reapplied);
    }

    public string Disable()
    {
        var backup = Pending;
        if (backup == null)
        {
            backend.ReleaseSessionHandle();
            return "Không có thay đổi Game Mode cần khôi phục.";
        }
        var warnings = RestoreSnapshot(backup);
        backend.ReleaseSessionHandle();
        store.Save<WifiGameModeBackup?>(FileName, null);
        return warnings.Count == 0
            ? "Đã khôi phục Wi-Fi Game Mode."
            : "Đã khôi phục một phần: " + string.Join(" · ", warnings);
    }

    public string? RecoverIfPending()
    {
        var backup = Pending;
        return backup == null ? null : Disable();
    }

    List<string> RestoreSnapshot(WifiGameModeBackup backup)
    {
        var warnings = new List<string>();
        if (backup.AppliedBackgroundScan && backup.OrigBackgroundScan.HasValue)
        {
            uint err = backend.WriteWlanBool(backup.AdapterId, OpcodeBackgroundScan, backup.OrigBackgroundScan.Value);
            if (err != 0) warnings.Add($"Quét nền ({err})");
        }
        if (backup.AppliedMediaStreaming && backup.OrigMediaStreaming.HasValue)
        {
            uint err = backend.WriteWlanBool(backup.AdapterId, OpcodeMediaStreaming, backup.OrigMediaStreaming.Value);
            if (err != 0) warnings.Add($"Media Streaming ({err})");
        }
        if (backup.AppliedPowerPlan && backup.PowerScheme is { } scheme &&
            backup.OrigAcWifiPower is { } ac && backup.OrigDcWifiPower is { } dc)
        {
            if (!backend.WriteWifiPowerPlan(scheme, ac, dc))
                warnings.Add("Power Plan Wi-Fi");
        }
        if (backup.AppliedPcieAspm && backup.PowerScheme is { } aspmScheme &&
            backup.OrigAcPcieAspm is { } acAspm && backup.OrigDcPcieAspm is { } dcAspm)
        {
            if (!backend.WritePcieAspm(aspmScheme, acAspm, dcAspm))
                warnings.Add("PCIe ASPM");
        }
        return warnings;
    }
}

sealed class WindowsWifiRuntimeBackend : IWifiRuntimeBackend
{
    static readonly Guid SubWifi = new("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1");
    static readonly Guid WifiPowerSetting = new("12bbebe6-58d6-4636-95bb-3217ef867c1a");
    static readonly Guid SubPciExpress = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    static readonly Guid PcieAspmSetting = new("ee12f906-d277-404b-b6da-e5fa1a576df5");
    readonly object handleLock = new();
    IntPtr sessionHandle = IntPtr.Zero;

    public bool? ReadWlanBool(Guid adapter, int opcode, out uint error)
    {
        lock (handleLock)
        {
            if (sessionHandle != IntPtr.Zero)
                return QueryWlanBool(sessionHandle, adapter, opcode, out error);

            error = WlanOpenHandle(2, IntPtr.Zero, out _, out var tempHandle);
            if (error != 0) return null;
            try { return QueryWlanBool(tempHandle, adapter, opcode, out error); }
            finally { WlanCloseHandle(tempHandle, IntPtr.Zero); }
        }
    }

    static bool? QueryWlanBool(IntPtr handle, Guid adapter, int opcode, out uint error)
    {
        error = WlanQueryInterface(handle, ref adapter, opcode, IntPtr.Zero, out int size, out IntPtr data, out _);
        if (error != 0 || data == IntPtr.Zero) return null;
        try { return size >= 4 ? Marshal.ReadInt32(data) != 0 : null; }
        finally { WlanFreeMemory(data); }
    }

    public uint WriteWlanBool(Guid adapter, int opcode, bool value)
    {
        lock (handleLock)
        {
            if (sessionHandle == IntPtr.Zero)
            {
                uint openErr = WlanOpenHandle(2, IntPtr.Zero, out _, out var handle);
                if (openErr != 0) return openErr;
                sessionHandle = handle;
            }
            int raw = value ? 1 : 0;
            // Keep sessionHandle open while Game Mode is active; wlansvc reverts background-scan/media-streaming on WlanCloseHandle.
            return WlanSetInterface(sessionHandle, ref adapter, opcode, 4, ref raw, IntPtr.Zero);
        }
    }

    public void ReleaseSessionHandle()
    {
        lock (handleLock)
        {
            if (sessionHandle != IntPtr.Zero)
            {
                WlanCloseHandle(sessionHandle, IntPtr.Zero);
                sessionHandle = IntPtr.Zero;
            }
        }
    }

    public (Guid Scheme, uint Ac, uint Dc)? ReadWifiPowerPlan() => ReadPowerSetting(SubWifi, WifiPowerSetting);
    public bool WriteWifiPowerPlan(Guid scheme, uint ac, uint dc) => WritePowerSetting(scheme, SubWifi, WifiPowerSetting, ac, dc);

    public (Guid Scheme, uint Ac, uint Dc)? ReadPcieAspm() => ReadPowerSetting(SubPciExpress, PcieAspmSetting);
    public bool WritePcieAspm(Guid scheme, uint ac, uint dc) => WritePowerSetting(scheme, SubPciExpress, PcieAspmSetting, ac, dc);

    static (Guid Scheme, uint Ac, uint Dc)? ReadPowerSetting(Guid subGroup, Guid settingGuid)
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr schemePtr) != 0 || schemePtr == IntPtr.Zero)
            return null;
        try
        {
            var scheme = Marshal.PtrToStructure<Guid>(schemePtr);
            var sub = subGroup;
            var setting = settingGuid;
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint ac) != 0) return null;
            if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint dc) != 0) return null;
            return (scheme, ac, dc);
        }
        finally { LocalFree(schemePtr); }
    }

    static bool WritePowerSetting(Guid scheme, Guid subGroup, Guid settingGuid, uint ac, uint dc)
    {
        var sub = subGroup;
        var setting = settingGuid;
        if (PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, ac) != 0) return false;
        if (PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, dc) != 0) return false;
        return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
    }

    [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
    [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr handle, ref Guid id, int opcode, IntPtr reserved,
        out int size, out IntPtr data, out int valueType);
    [DllImport("wlanapi.dll")] static extern uint WlanSetInterface(IntPtr handle, ref Guid id, int opcode, uint dataSize,
        ref int data, IntPtr reserved);
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr rootPowerKey, out IntPtr activePolicyGuid);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr rootPowerKey, ref Guid schemeGuid);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupGuid, ref Guid settingGuid, out uint acValueIndex);
    [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupGuid, ref Guid settingGuid, out uint dcValueIndex);
    [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupGuid, ref Guid settingGuid, uint acValueIndex);
    [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupGuid, ref Guid settingGuid, uint dcValueIndex);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr handle);
}
