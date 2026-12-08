using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace WiFiGameOptimizer;

record BgThrottleRule(string PolicyName, string Executable, int MbpsLimit);

record BgThrottleBackup(BgThrottleRule[] Rules, bool Active);

interface IBgThrottleBackend
{
    Task CreateThrottles(BgThrottleRule[] rules);
    Task RemoveThrottles(string[] policyNames);
}

sealed class BackgroundThrottleManager
{
    public const string Prefix = "WFR_Limit_";
    const string FileName = "throttle-backup.json";
    readonly StateStore store;
    readonly IBgThrottleBackend backend;

    public BackgroundThrottleManager(StateStore store, IBgThrottleBackend backend)
    {
        this.store = store;
        this.backend = backend;
    }

    public BgThrottleBackup? Current => store.Load<BgThrottleBackup>(FileName);

    public static IEnumerable<(string Executable, int MbpsLimit)> ParseApps(string raw, int mbpsLimit) =>
        raw.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && s.Length > 4)
            .Select(s => (s, Math.Clamp(mbpsLimit, 1, 100)));

    public async Task<int> ApplyForSession(IEnumerable<(string Executable, int MbpsLimit)> targets)
    {
        if (Current != null) await ClearSession();
        var list = targets.Where(t => !string.IsNullOrWhiteSpace(t.Executable) && t.MbpsLimit is >= 1 and <= 100)
            .DistinctBy(t => t.Executable, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (list.Length == 0) return 0;

        var rules = list.Select(t =>
        {
            string clean = new(t.Executable.Where(char.IsLetterOrDigit).ToArray());
            if (clean.Length == 0) clean = "App";
            return new BgThrottleRule(Prefix + clean, t.Executable.Trim(), t.MbpsLimit);
        }).ToArray();

        store.Save(FileName, new BgThrottleBackup(rules, false));
        try
        {
            await backend.CreateThrottles(rules);
            store.Save(FileName, new BgThrottleBackup(rules, true));
            return rules.Length;
        }
        catch
        {
            try { await backend.RemoveThrottles(rules.Select(r => r.PolicyName).ToArray()); }
            catch { }
            store.Save<BgThrottleBackup?>(FileName, null);
            throw;
        }
    }

    public async Task ClearSession()
    {
        var backup = Current;
        if (backup == null) return;
        foreach (var r in backup.Rules)
        {
            if (!r.PolicyName.StartsWith(Prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Từ chối xóa policy không mang tiền tố WFR_Limit_.");
        }
        await backend.RemoveThrottles(backup.Rules.Select(r => r.PolicyName).ToArray());
        store.Save<BgThrottleBackup?>(FileName, null);
    }

    public async Task<string?> RecoverIfPending()
    {
        var backup = Current;
        if (backup == null) return null;
        int count = backup.Rules.Length;
        await ClearSession();
        return $"Đã gỡ {count} giới hạn tải nền (WFR_Limit_*) từ lần chạy trước.";
    }
}

sealed class WindowsBgThrottleBackend : IBgThrottleBackend
{
    public async Task CreateThrottles(BgThrottleRule[] rules)
    {
        if (rules.Length == 0) return;
        if (!WifiInfo.IsAdmin)
            throw new InvalidOperationException("Cần quyền Quản trị để giới hạn băng thông ứng dụng nền.");
        var lines = new List<string> { "$ErrorActionPreference='Stop'" };
        foreach (var r in rules)
        {
            string p = r.PolicyName.Replace("'", "''");
            string exe = r.Executable.Replace("'", "''");
            long bps = r.MbpsLimit * 1_000_000L;
            lines.Add($"if (Get-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -ErrorAction SilentlyContinue) {{ Remove-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -Confirm:$false }}");
            lines.Add($"try {{ New-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -AppPathNameMatchCondition '{exe}' -ThrottleRateActionBitsPerSecond {bps} -NetworkProfile All -ErrorAction Stop | Out-Null }} catch {{ New-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -AppPathNameMatchCondition '{exe}' -ThrottleRateActionBitsPerSecond {bps} -ErrorAction Stop | Out-Null }}");
        }
        await WindowsNicPropertyBackend.RunPowerShell(string.Join("; ", lines), 30);
    }

    public async Task RemoveThrottles(string[] policyNames)
    {
        if (policyNames.Length == 0) return;
        if (!WifiInfo.IsAdmin)
            throw new InvalidOperationException("Cần quyền Quản trị để gỡ giới hạn băng thông.");
        var lines = new List<string> { "$ErrorActionPreference='Stop'" };
        foreach (string name in policyNames)
        {
            if (!name.StartsWith(BackgroundThrottleManager.Prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Từ chối xóa policy ngoài phạm vi WFR_Limit_.");
            string p = name.Replace("'", "''");
            lines.Add($"if (Get-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -ErrorAction SilentlyContinue) {{ Remove-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -Confirm:$false }}");
        }
        await WindowsNicPropertyBackend.RunPowerShell(string.Join("; ", lines), 25);
    }
}
