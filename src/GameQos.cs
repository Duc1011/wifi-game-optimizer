using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WiFiGameOptimizer;

record GameQosBackup(string PolicyName, string Executable, int DscpValue, bool ModifiedNlaRegistry,
    string? OriginalNlaValue, bool Active, string PolicyStore = "ActiveStore", string[]? ExtraPolicyNames = null);

record NlaBackup(string? OriginalNlaValue);

interface IGameQosBackend
{
    Task<string> CreatePolicies((string PolicyName, string Executable)[] entries, int dscp);
    Task RemovePolicies(string[] policyNames, string policyStore);
    Task<bool> PolicyExists(string policyName, string policyStore);
    string? ReadNlaDisabled();
    void WriteNlaDisabled(string? value);
}

sealed class GameQos
{
    public const string Prefix = "WFR_Game_";
    internal const string FileName = "qos-backup.json";
    internal const string NlaFileName = "nla-backup.json";
    readonly StateStore store;
    readonly IGameQosBackend backend;

    public GameQos(StateStore store, IGameQosBackend backend)
    {
        this.store = store;
        this.backend = backend;
    }

    internal IGameQosBackend Backend => backend;
    internal StateStore Store => store;

    public GameQosBackup? Current => store.Load<GameQosBackup>(FileName);
    public NlaBackup? PendingNla => store.Load<NlaBackup>(NlaFileName);

    internal static string ResolveStore(string? storeName) =>
        string.IsNullOrWhiteSpace(storeName) ? "PersistentStore" : storeName;

    static string MakePolicyName(string executable)
    {
        string safeName = Prefix + new string(executable.Where(char.IsLetterOrDigit).ToArray());
        return safeName == Prefix ? safeName + "App" : safeName;
    }

    internal static (string PolicyName, string Executable)[] BuildEntries(string executable, string[]? extraExecutables)
    {
        if (string.IsNullOrWhiteSpace(executable))
            throw new InvalidOperationException("Chưa nhập tên tệp .exe của game.");

        var entriesList = new List<(string PolicyName, string Executable)>();
        var seenExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in new[] { executable }.Concat(extraExecutables ?? Array.Empty<string>()))
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string trimmed = raw.Trim();
            if (!seenExes.Add(trimmed)) continue;
            string pName = MakePolicyName(trimmed);
            if (!seenNames.Add(pName)) continue;
            entriesList.Add((pName, trimmed));
        }
        return entriesList.ToArray();
    }

    internal async Task<bool> IsAlreadyApplied((string PolicyName, string Executable)[] entries, int dscp)
    {
        if (entries.Length == 0) return false;
        string[] extraNames = entries.Skip(1).Select(e => e.PolicyName).ToArray();
        if (Current is { Active: true } cur &&
            ResolveStore(cur.PolicyStore).Equals("ActiveStore", StringComparison.OrdinalIgnoreCase) &&
            cur.Executable.Equals(entries[0].Executable, StringComparison.OrdinalIgnoreCase) &&
            cur.DscpValue == dscp &&
            (cur.ExtraPolicyNames ?? Array.Empty<string>()).SequenceEqual(extraNames, StringComparer.OrdinalIgnoreCase))
        {
            return await backend.PolicyExists(cur.PolicyName, "ActiveStore").ConfigureAwait(false);
        }
        return false;
    }

    public async Task Apply(string executable, int dscp, params string[] extraExecutables)
    {
        if (string.IsNullOrWhiteSpace(executable))
            throw new InvalidOperationException("Chưa nhập tên tệp .exe của game.");
        if (dscp is not (46 or 34))
            throw new InvalidOperationException("Chỉ hỗ trợ DSCP 46 (EF / AC_VO) hoặc 34 (AF41 / AC_VI).");

        var entries = BuildEntries(executable, extraExecutables);
        string[] extraNames = entries.Skip(1).Select(e => e.PolicyName).ToArray();

        if (await IsAlreadyApplied(entries, dscp).ConfigureAwait(false))
            return;

        if (Current != null)
        {
            // Remove existing QoS policies while preserving any NLA original backup if already tracked.
            var old = Current;
            var oldNames = new[] { old.PolicyName }.Concat(old.ExtraPolicyNames ?? Array.Empty<string>()).ToArray();
            foreach (string name in oldNames)
            {
                if (!name.StartsWith(Prefix, StringComparison.Ordinal))
                    throw new InvalidOperationException("Tên policy không thuộc phạm vi ứng dụng.");
            }
            await backend.RemovePolicies(oldNames, ResolveStore(old.PolicyStore)).ConfigureAwait(false);
            store.Save<GameQosBackup?>(FileName, null);
        }

        string? origNla = backend.ReadNlaDisabled();
        bool modifyNla = origNla != "1";
        bool createdNlaBackup = false;
        var existingNla = PendingNla;
        string? effectiveOrigNla = existingNla != null ? existingNla.OriginalNlaValue : origNla;
        bool effectiveModifiedNla = existingNla != null || modifyNla;

        var backup = new GameQosBackup(entries[0].PolicyName, entries[0].Executable, dscp, effectiveModifiedNla,
            effectiveOrigNla, false, "ActiveStore", extraNames.Length > 0 ? extraNames : null);
        store.Save(FileName, backup);

        string usedStore = "ActiveStore";
        try
        {
            if (modifyNla)
            {
                if (existingNla == null)
                {
                    store.Save(NlaFileName, new NlaBackup(origNla));
                    createdNlaBackup = true;
                }
                backend.WriteNlaDisabled("1");
            }
            usedStore = await backend.CreatePolicies(entries, dscp).ConfigureAwait(false);
            store.Save(FileName, backup with { Active = true, PolicyStore = usedStore });
        }
        catch
        {
            try
            {
                await backend.RemovePolicies(entries.Select(e => e.PolicyName).ToArray(), usedStore).ConfigureAwait(false);
                if (modifyNla) backend.WriteNlaDisabled(origNla);
                if (createdNlaBackup) store.Save<NlaBackup?>(NlaFileName, null);
                store.Save<GameQosBackup?>(FileName, null);
            }
            catch { }
            throw;
        }
    }

    public async Task Remove()
    {
        var backup = Current;
        var nlaBackup = PendingNla;
        if (backup == null && nlaBackup == null) return;

        if (backup != null)
        {
            var allNames = new[] { backup.PolicyName }.Concat(backup.ExtraPolicyNames ?? Array.Empty<string>()).ToArray();
            foreach (string name in allNames)
            {
                if (!name.StartsWith(Prefix, StringComparison.Ordinal))
                    throw new InvalidOperationException("Tên policy không thuộc phạm vi ứng dụng.");
            }
            await backend.RemovePolicies(allNames, ResolveStore(backup.PolicyStore)).ConfigureAwait(false);
        }

        if (nlaBackup != null)
        {
            backend.WriteNlaDisabled(nlaBackup.OriginalNlaValue);
            store.Save<NlaBackup?>(NlaFileName, null);
        }
        else if (backup is { ModifiedNlaRegistry: true })
        {
            backend.WriteNlaDisabled(backup.OriginalNlaValue);
        }

        if (backup != null)
            store.Save<GameQosBackup?>(FileName, null);
    }

    public async Task<bool> SyncActiveState()
    {
        var cur = Current;
        if (cur is not { Active: true }) return false;
        if (!ResolveStore(cur.PolicyStore).Equals("ActiveStore", StringComparison.OrdinalIgnoreCase))
            return false;
        if (await backend.PolicyExists(cur.PolicyName, "ActiveStore").ConfigureAwait(false))
            return false;

        if (cur.ModifiedNlaRegistry && PendingNla == null)
            store.Save(NlaFileName, new NlaBackup(cur.OriginalNlaValue));
        store.Save<GameQosBackup?>(FileName, null);
        return true;
    }
}

sealed class WindowsGameQosBackend : IGameQosBackend
{
    const string QosKeyPath = @"SYSTEM\CurrentControlSet\Services\Tcpip\QoS";
    const string NlaValueName = "Do not use NLA";

    static string ValidateStore(string policyStore)
    {
        if (string.Equals(policyStore, "ActiveStore", StringComparison.OrdinalIgnoreCase)) return "ActiveStore";
        if (string.Equals(policyStore, "PersistentStore", StringComparison.OrdinalIgnoreCase)) return "PersistentStore";
        throw new ArgumentException("PolicyStore không hợp lệ.", nameof(policyStore));
    }

    public string? ReadNlaDisabled()
    {
        using var key = Registry.LocalMachine.OpenSubKey(QosKeyPath);
        return key?.GetValue(NlaValueName)?.ToString();
    }

    public void WriteNlaDisabled(string? value)
    {
        if (!WifiInfo.IsAdmin)
            throw new InvalidOperationException("Cần quyền Quản trị để chỉnh khóa Tcpip\\QoS.");
        using var key = Registry.LocalMachine.CreateSubKey(QosKeyPath, writable: true)
            ?? throw new InvalidOperationException("Không mở được khóa registry Tcpip\\QoS.");
        if (value == null) key.DeleteValue(NlaValueName, false);
        else key.SetValue(NlaValueName, value, RegistryValueKind.String);
    }

    internal static List<string> BuildCreatePolicyStatements((string PolicyName, string Executable)[] entries, int dscp)
    {
        var lines = new List<string>();
        foreach (var (policyName, executable) in entries)
        {
            string p = policyName.Replace("'", "''");
            string exe = executable.Replace("'", "''");
            lines.Add($"if (Get-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -ErrorAction SilentlyContinue) {{ Remove-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -Confirm:$false -ErrorAction Stop }}");
            lines.Add($"try {{ New-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -AppPathNameMatchCondition '{exe}' -IPProtocolMatchCondition Both -DSCPAction {dscp} -NetworkProfile All -ErrorAction Stop | Out-Null }} catch {{ New-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -AppPathNameMatchCondition '{exe}' -IPProtocolMatchCondition Both -DSCPAction {dscp} -ErrorAction Stop | Out-Null }}");
        }
        string primary = entries[0].PolicyName.Replace("'", "''");
        lines.Add($"if (-not (Get-NetQosPolicy -PolicyStore ActiveStore -Name '{primary}' -ErrorAction SilentlyContinue)) {{ throw 'Không xác minh được QoS policy trong ActiveStore.' }}");
        return lines;
    }

    public async Task<string> CreatePolicies((string PolicyName, string Executable)[] entries, int dscp)
    {
        if (entries.Length == 0) return "ActiveStore";
        if (!WifiInfo.IsAdmin)
            throw new InvalidOperationException("Cần mở ứng dụng với quyền Quản trị để tạo NetQosPolicy.");
        var lines = new List<string> { "$ErrorActionPreference='Stop'" };
        lines.AddRange(BuildCreatePolicyStatements(entries, dscp));
        await WindowsNicPropertyBackend.RunPowerShell(string.Join("; ", lines), 25).ConfigureAwait(false);
        return "ActiveStore";
    }

    public async Task RemovePolicies(string[] policyNames, string policyStore)
    {
        if (policyNames.Length == 0) return;
        if (!WifiInfo.IsAdmin)
            throw new InvalidOperationException("Cần mở ứng dụng với quyền Quản trị để gỡ NetQosPolicy.");
        string storeName = ValidateStore(policyStore);
        var lines = new List<string> { "$ErrorActionPreference='Stop'" };
        foreach (string policyName in policyNames)
        {
            if (!policyName.StartsWith(GameQos.Prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Từ chối xóa policy không mang tiền tố WFR_Game_.");
            string p = policyName.Replace("'", "''");
            lines.Add($"if (Get-NetQosPolicy -PolicyStore {storeName} -Name '{p}' -ErrorAction SilentlyContinue) {{ Remove-NetQosPolicy -PolicyStore {storeName} -Name '{p}' -Confirm:$false }}");
        }
        await WindowsNicPropertyBackend.RunPowerShell(string.Join("; ", lines), 25).ConfigureAwait(false);
    }

    public async Task<bool> PolicyExists(string policyName, string policyStore)
    {
        string storeName = ValidateStore(policyStore);
        string p = policyName.Replace("'", "''");
        string cmd = $"if (Get-NetQosPolicy -PolicyStore {storeName} -Name '{p}' -ErrorAction SilentlyContinue) {{ 'YES' }}";
        string output = await WindowsNicPropertyBackend.RunPowerShellWithOutput(cmd, 15).ConfigureAwait(false);
        return output.Contains("YES", StringComparison.Ordinal);
    }
}
