using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace WiFiGameOptimizer;

record WifiGameModeBackup(Guid AdapterId, string AdapterName, bool? OrigBackgroundScan, bool? OrigMediaStreaming,
    Guid? PowerScheme, uint? OrigAcWifiPower, uint? OrigDcWifiPower, bool AppliedBackgroundScan,
    bool AppliedMediaStreaming, bool AppliedPowerPlan, bool Active,
    uint? OrigAcPcieAspm = null, uint? OrigDcPcieAspm = null, bool AppliedPcieAspm = false,
    IReadOnlyList<PowerGuard>? Guards = null);

enum PowerKind { WifiPower, PcieAspm }

/// <summary>
/// One power-plan setting WiFiFix holds at 0/0 during a session, on one plan.
/// OrigAc/OrigDc is the value to hand back when the session ends. It follows other apps:
/// if something else (another optimizer, Windows, a vendor tool) changes the value mid-session,
/// that new value becomes the one restored, so WiFiFix never undoes another app's change.
/// </summary>
record PowerGuard(Guid Scheme, PowerKind Kind, uint OrigAc, uint OrigDc, bool Applied,
    int Overrides = 0, bool Yielded = false, bool RestoreAttempted = false);

record WifiGameModeStatus(bool Active, bool? BackgroundScanEnabled, bool? MediaStreamingMode,
    uint? AcWifiPowerIndex, uint? DcWifiPowerIndex, string Summary);

interface IWifiRuntimeBackend
{
    bool? ReadWlanBool(Guid adapter, int opcode, out uint error);
    uint WriteWlanBool(Guid adapter, int opcode, bool value);
    void ReleaseSessionHandle();
    (Guid Scheme, uint Ac, uint Dc)? ReadWifiPowerPlan();
    /// <summary>Writes the values on <paramref name="scheme"/>. Must never switch the active plan.</summary>
    bool WriteWifiPowerPlan(Guid scheme, uint ac, uint dc);
    (Guid Scheme, uint Ac, uint Dc)? ReadPcieAspm() => null;
    bool WritePcieAspm(Guid scheme, uint ac, uint dc) => false;
    (uint Ac, uint Dc)? ReadWifiPowerPlanFor(Guid scheme) =>
        ReadWifiPowerPlan() is { } p && p.Scheme == scheme ? (p.Ac, p.Dc) : null;
    (uint Ac, uint Dc)? ReadPcieAspmFor(Guid scheme) =>
        ReadPcieAspm() is { } a && a.Scheme == scheme ? (a.Ac, a.Dc) : null;
    bool IsPowerSchemeMissing(Guid scheme) => false;
    bool RefreshCurrentPowerScheme(Guid scheme) => true;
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
    // Enable / EnsureApplied (3.5 s monitor, thread pool) / Disable (UI, auto-off, exit) must not interleave,
    // or a late watchdog save could resurrect a session that was just restored.
    readonly object gate = new();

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
        lock (gate) return EnableCore(wifi);
    }

    string EnableCore(WifiAdapter wifi)
    {
        if (Pending is { Active: true })
            return "Wi-Fi Game Mode đang bật.";
        if (Pending != null)
        {
            string recovery = DisableCore();
            if (Pending != null)
                throw new InvalidOperationException("Cần khôi phục phiên trước: " + recovery);
        }

        bool? origBg = backend.ReadWlanBool(wifi.Id, OpcodeBackgroundScan, out uint bgReadErr);
        bool? origMedia = backend.ReadWlanBool(wifi.Id, OpcodeMediaStreaming, out uint mediaReadErr);
        var power = backend.ReadWifiPowerPlan();
        var aspm = backend.ReadPcieAspm();

        var backup = new WifiGameModeBackup(wifi.Id, wifi.Name, origBg, origMedia,
            power?.Scheme ?? aspm?.Scheme, power?.Ac, power?.Dc, false, false, false, false,
            aspm?.Ac, aspm?.Dc, false, Array.Empty<PowerGuard>());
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
                    backup = backup with { AppliedBackgroundScan = true };
                    store.Save(FileName, backup);
                    uint err = backend.WriteWlanBool(wifi.Id, OpcodeBackgroundScan, false);
                    var current = backend.ReadWlanBool(wifi.Id, OpcodeBackgroundScan, out _);
                    if (current == origBg)
                    {
                        backup = backup with { AppliedBackgroundScan = false };
                        store.Save(FileName, backup);
                    }
                    if (err == 0 && current == false)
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
                    backup = backup with { AppliedMediaStreaming = true };
                    store.Save(FileName, backup);
                    uint err = backend.WriteWlanBool(wifi.Id, OpcodeMediaStreaming, true);
                    var current = backend.ReadWlanBool(wifi.Id, OpcodeMediaStreaming, out _);
                    if (current == origMedia)
                    {
                        backup = backup with { AppliedMediaStreaming = false };
                        store.Save(FileName, backup);
                    }
                    if (err == 0 && current == true)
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
                appliedPower = ApplyInitialPower(ref backup, p, PowerKind.WifiPower, notes);
            if (aspm is { } a)
                appliedAspm = ApplyInitialPower(ref backup, a, PowerKind.PcieAspm, notes);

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
                AppliedPowerPlan = appliedPower,
                AppliedPcieAspm = appliedAspm,
                Active = true
            };
            store.Save(FileName, backup);
            return string.Join(" · ", notes);
        }
        catch
        {
            DisableCore();
            throw;
        }
    }

    bool ApplyInitialPower(ref WifiGameModeBackup backup, (Guid Scheme, uint Ac, uint Dc) setting,
        PowerKind kind, List<string> notes)
    {
        var guard = new PowerGuard(setting.Scheme, kind, setting.Ac, setting.Dc, Applied: false);
        if (setting is { Ac: 0, Dc: 0 })
        {
            backup = SaveGuard(backup, guard);
            notes.Add($"{Label(kind)} đã ở {OptimalLabel(kind)}");
            return false;
        }

        // Writing AC and DC is not atomic. Record both originals before either can change.
        guard = guard with { Applied = true };
        backup = SaveGuard(backup, guard);
        bool wrote = Write(guard.Scheme, kind, 0, 0);
        if (wrote && ReadFor(guard.Scheme, kind) is { Ac: 0, Dc: 0 })
        {
            notes.Add($"{Label(kind)} = {OptimalLabel(kind)}");
            return true;
        }

        if (wrote && kind == PowerKind.WifiPower)
            throw new InvalidOperationException("Không xác minh được Power Plan Wi-Fi sau khi đổi.");

        bool restored = RestorePowerGuard(guard);
        backup = SaveGuard(backup, guard with { Applied = !restored, Yielded = true, RestoreAttempted = !restored });
        notes.Add(restored
            ? $"Không áp dụng được {Label(kind)}"
            : $"Chưa khôi phục được {Label(kind)}, đã giữ bản sao lưu");
        return false;
    }

    public string? EnsureApplied(WifiAdapter? wifi)
    {
        lock (gate) return EnsureAppliedCore(wifi);
    }

    string? EnsureAppliedCore(WifiAdapter? wifi)
    {
        var b = Pending;
        if (b is not { Active: true }) return null;

        var reapplied = new List<string>();
        if (wifi != null && b.AdapterId == wifi.Id)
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

        var notes = new List<string>();
        if (reapplied.Count > 0) notes.Add("Đã khôi phục handle Wi-Fi Game Mode: " + string.Join(" · ", reapplied));
        notes.AddRange(GuardPowerSettings(b));
        return notes.Count == 0 ? null : string.Join(" · ", notes);
    }

    /// <summary>Times another app may override a held setting in one session before WiFiFix stops fighting it.</summary>
    public const int MaxOverridesPerSession = 3;

    /// <summary>
    /// Keeps Wi-Fi power = Max Perf and PCIe ASPM = Off on the plan that is active right now, for the whole session.
    /// - Another app changed a held value: its value becomes the restore value, then WiFiFix holds 0/0 again.
    /// - The active plan changed (another app switched plans): the new plan is adopted with its own restore values.
    /// - The same setting keeps being overridden: WiFiFix yields instead of fighting in a loop.
    /// Never switches plans itself.
    /// </summary>
    List<string> GuardPowerSettings(WifiGameModeBackup b)
    {
        var notes = new List<string>();

        foreach (var kind in new[] { PowerKind.WifiPower, PowerKind.PcieAspm })
        {
            var guards = GuardsOf(b).ToList();
            if (!guards.Any(g => g.Kind == kind && !g.Yielded)) continue;
            if (ReadActive(kind) is not { } cur) continue;
            if (cur.Ac == 0 && cur.Dc == 0) continue;

            int idx = guards.FindIndex(g => g.Scheme == cur.Scheme && g.Kind == kind);
            PowerGuard guard;
            bool adopted = idx < 0;
            if (adopted)
            {
                guard = new(cur.Scheme, kind, cur.Ac, cur.Dc, Applied: false);
            }
            else
            {
                var old = guards[idx];
                if (old.Yielded) continue;
                guard = old with
                {
                    OrigAc = cur.Ac != 0 ? cur.Ac : old.OrigAc,
                    OrigDc = cur.Dc != 0 ? cur.Dc : old.OrigDc,
                    Overrides = old.Overrides + 1
                };
                if (guard.Overrides >= MaxOverridesPerSession)
                {
                    b = SaveGuard(b, guard with { Yielded = true });
                    notes.Add($"Có app khác liên tục đổi {Label(kind)} → WiFiFix nhường, không ghi đè nữa");
                    continue;
                }
            }

            // Recovery must also know about a newly adopted plan if the app stops during this write.
            guard = guard with { Applied = true };
            b = SaveGuard(b, guard);
            if (Write(cur.Scheme, kind, 0, 0) && ReadFor(cur.Scheme, kind) is { Ac: 0, Dc: 0 })
            {
                notes.Add(adopted
                    ? $"Power plan vừa đổi → giữ {Label(kind)} = {OptimalLabel(kind)} trên plan mới"
                    : $"App khác vừa đổi {Label(kind)} → giữ {OptimalLabel(kind)} tới hết phiên");
            }
            else
            {
                bool restored = RestorePowerGuard(guard);
                b = SaveGuard(b, guard with { Applied = !restored, Yielded = true, RestoreAttempted = !restored });
                notes.Add(restored
                    ? $"Không giữ được {Label(kind)}"
                    : $"Chưa khôi phục được {Label(kind)}, đã giữ bản sao lưu");
            }
        }

        return notes;
    }

    WifiGameModeBackup SaveGuard(WifiGameModeBackup backup, PowerGuard guard)
    {
        var guards = GuardsOf(backup).ToList();
        int index = guards.FindIndex(g => g.Scheme == guard.Scheme && g.Kind == guard.Kind);
        if (index < 0) guards.Add(guard);
        else guards[index] = guard;
        var updated = backup with { Guards = guards.ToArray() };
        store.Save(FileName, updated);
        return updated;
    }

    static string Label(PowerKind kind) => kind == PowerKind.WifiPower ? "Power Plan Wi-Fi" : "PCIe ASPM";
    static string OptimalLabel(PowerKind kind) => kind == PowerKind.WifiPower ? "Max Perf" : "Off";

    (Guid Scheme, uint Ac, uint Dc)? ReadActive(PowerKind kind) =>
        kind == PowerKind.WifiPower ? backend.ReadWifiPowerPlan() : backend.ReadPcieAspm();

    (uint Ac, uint Dc)? ReadFor(Guid scheme, PowerKind kind) =>
        kind == PowerKind.WifiPower ? backend.ReadWifiPowerPlanFor(scheme) : backend.ReadPcieAspmFor(scheme);

    bool Write(Guid scheme, PowerKind kind, uint ac, uint dc) =>
        kind == PowerKind.WifiPower ? backend.WriteWifiPowerPlan(scheme, ac, dc) : backend.WritePcieAspm(scheme, ac, dc);

    /// <summary>Guards of a session; backups written by v1.1 (no Guards field) are converted from their legacy fields.</summary>
    static IEnumerable<PowerGuard> GuardsOf(WifiGameModeBackup b)
    {
        if (b.Guards != null) return b.Guards;
        var legacy = new List<PowerGuard>();
        if (b.PowerScheme is { } scheme)
        {
            if (b.OrigAcWifiPower is { } ac && b.OrigDcWifiPower is { } dc)
                legacy.Add(new(scheme, PowerKind.WifiPower, ac, dc, b.AppliedPowerPlan));
            if (b.OrigAcPcieAspm is { } aAc && b.OrigDcPcieAspm is { } aDc)
                legacy.Add(new(scheme, PowerKind.PcieAspm, aAc, aDc, b.AppliedPcieAspm));
        }
        return legacy;
    }

    public string Disable()
    {
        lock (gate) return DisableCore();
    }

    string DisableCore()
    {
        var backup = Pending;
        if (backup == null)
        {
            backend.ReleaseSessionHandle();
            return "Không có thay đổi Game Mode cần khôi phục.";
        }
        backup = backup with { Active = false };
        store.Save(FileName, backup);
        var warnings = new List<string>();
        try { RestoreSnapshot(backup, warnings); }
        finally { backend.ReleaseSessionHandle(); }
        return warnings.Count == 0
            ? "Đã khôi phục Wi-Fi Game Mode."
            : "Đã khôi phục một phần, vẫn giữ bản sao lưu: " + string.Join(" · ", warnings);
    }

    public string? RecoverIfPending()
    {
        lock (gate) return Pending == null ? null : DisableCore();
    }

    void RestoreSnapshot(WifiGameModeBackup backup, List<string> warnings)
    {
        bool pendingBg = backup.AppliedBackgroundScan
            && !RestoreWlanFlag(backup.AdapterId, OpcodeBackgroundScan, backup.OrigBackgroundScan);
        bool pendingMedia = backup.AppliedMediaStreaming
            && !RestoreWlanFlag(backup.AdapterId, OpcodeMediaStreaming, backup.OrigMediaStreaming);
        if (pendingBg) warnings.Add("Quét nền");
        if (pendingMedia) warnings.Add("Media Streaming");
        var pendingGuards = new List<PowerGuard>();
        foreach (var guard in GuardsOf(backup))
        {
            if (guard.Applied && !RestorePowerGuard(guard))
            {
                pendingGuards.Add(guard with { RestoreAttempted = true });
                warnings.Add(Label(guard.Kind));
            }
        }
        store.Save<WifiGameModeBackup?>(FileName, warnings.Count == 0 ? null : backup with
        {
            AppliedBackgroundScan = pendingBg,
            AppliedMediaStreaming = pendingMedia,
            AppliedPowerPlan = pendingGuards.Any(g => g.Kind == PowerKind.WifiPower && g.Scheme == backup.PowerScheme),
            AppliedPcieAspm = pendingGuards.Any(g => g.Kind == PowerKind.PcieAspm && g.Scheme == backup.PowerScheme),
            Guards = pendingGuards.ToArray()
        });
    }

    bool RestoreWlanFlag(Guid adapter, int opcode, bool? original)
    {
        if (original is not bool value) return true;
        if (backend.ReadWlanBool(adapter, opcode, out _) == value) return true;
        return backend.WriteWlanBool(adapter, opcode, value) == 0
            && backend.ReadWlanBool(adapter, opcode, out _) == value;
    }

    bool RestorePowerGuard(PowerGuard guard)
    {
        if (ReadFor(guard.Scheme, guard.Kind) is not { } cur)
            return backend.IsPowerSchemeMissing(guard.Scheme);

        // Preserve indices another app changed, even when we still own the other half of this pair.
        uint ac = cur.Ac == 0 ? guard.OrigAc : cur.Ac;
        uint dc = cur.Dc == 0 ? guard.OrigDc : cur.Dc;
        if (ac == cur.Ac && dc == cur.Dc)
            return !guard.RestoreAttempted || backend.RefreshCurrentPowerScheme(guard.Scheme);
        return Write(guard.Scheme, guard.Kind, ac, dc) && ReadFor(guard.Scheme, guard.Kind) == (ac, dc);
    }
}

sealed class WindowsWifiRuntimeBackend : IWifiRuntimeBackend
{
    const uint AccessScheme = 16;
    const uint ErrorNoMoreItems = 259;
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

    public (uint Ac, uint Dc)? ReadWifiPowerPlanFor(Guid scheme) => ReadPowerSettingFor(scheme, SubWifi, WifiPowerSetting);
    public (uint Ac, uint Dc)? ReadPcieAspmFor(Guid scheme) => ReadPowerSettingFor(scheme, SubPciExpress, PcieAspmSetting);

    public bool IsPowerSchemeMissing(Guid scheme)
    {
        var buffer = new byte[16];
        for (uint index = 0; ; index++)
        {
            uint size = (uint)buffer.Length;
            uint result = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, buffer, ref size);
            if (result == ErrorNoMoreItems) return true;
            if (result != 0 || size != buffer.Length || new Guid(buffer) == scheme) return false;
        }
    }

    static Guid? ActiveScheme()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr schemePtr) != 0 || schemePtr == IntPtr.Zero)
            return null;
        try { return Marshal.PtrToStructure<Guid>(schemePtr); }
        finally { LocalFree(schemePtr); }
    }

    static (Guid Scheme, uint Ac, uint Dc)? ReadPowerSetting(Guid subGroup, Guid settingGuid)
    {
        if (ActiveScheme() is not { } scheme) return null;
        return ReadPowerSettingFor(scheme, subGroup, settingGuid) is { } v ? (scheme, v.Ac, v.Dc) : null;
    }

    static (uint Ac, uint Dc)? ReadPowerSettingFor(Guid scheme, Guid subGroup, Guid settingGuid)
    {
        var sub = subGroup;
        var setting = settingGuid;
        if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint ac) != 0) return null;
        if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint dc) != 0) return null;
        return (ac, dc);
    }

    static bool WritePowerSetting(Guid scheme, Guid subGroup, Guid settingGuid, uint ac, uint dc)
    {
        var sub = subGroup;
        var setting = settingGuid;
        if (PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, ac) != 0) return false;
        if (PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, dc) != 0) return false;
        // Re-applying the plan is only needed (and only done) when it is the active one, so the new values take
        // effect now. Never activate any other plan: that would undo a plan switch made by the user or another app.
        return RefreshPlanIfCurrent(scheme);
    }

    public bool RefreshCurrentPowerScheme(Guid scheme) => RefreshPlanIfCurrent(scheme);

    static bool RefreshPlanIfCurrent(Guid scheme) =>
        ActiveScheme() is { } active && (active != scheme || PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0);

    [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
    [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr handle, ref Guid id, int opcode, IntPtr reserved,
        out int size, out IntPtr data, out int valueType);
    [DllImport("wlanapi.dll")] static extern uint WlanSetInterface(IntPtr handle, ref Guid id, int opcode, uint dataSize,
        ref int data, IntPtr reserved);
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr rootPowerKey, out IntPtr activePolicyGuid);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr rootPowerKey, ref Guid schemeGuid);
    [DllImport("powrprof.dll")] static extern uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupGuid,
        uint accessFlags, uint index, [Out] byte[] buffer, ref uint bufferSize);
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
