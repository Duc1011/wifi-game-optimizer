using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace WiFiGameOptimizer;

record BgThrottleRule(string PolicyName, string Executable, int MbpsLimit);

record BgThrottleBackup(BgThrottleRule[] Rules, bool Active,
    string? MeteredProfileName = null, string? OrigWifiCost = null, bool AppliedMetered = false, string[]? SuspendedBitsIds = null);

record DownloadSuppressionSnapshot(string? ProfileName, string? OriginalCost, string[] BitsIds)
{
    public bool HasChanges => OriginalCost != null || BitsIds.Length > 0;
}

interface IBgThrottleBackend
{
    Task CreateThrottles(BgThrottleRule[] rules);
    Task RemoveThrottles(string[] policyNames);
    Task<DownloadSuppressionSnapshot> CaptureDownloadSuppression(string? profileName) =>
        Task.FromResult(new DownloadSuppressionSnapshot(null, null, Array.Empty<string>()));
    Task EnableDownloadSuppression(DownloadSuppressionSnapshot snapshot) => Task.CompletedTask;
    Task DisableDownloadSuppression(string? profileName, string? origCost, string[]? suspendedBits) =>
        Task.CompletedTask;
}

sealed class BackgroundThrottleManager
{
    public const string Prefix = "WFR_Limit_";
    internal const string FileName = "throttle-backup.json";
    readonly StateStore store;
    readonly IBgThrottleBackend backend;

    public BackgroundThrottleManager(StateStore store, IBgThrottleBackend backend)
    {
        this.store = store;
        this.backend = backend;
    }

    internal IBgThrottleBackend Backend => backend;
    internal StateStore Store => store;

    public BgThrottleBackup? Current => store.Load<BgThrottleBackup>(FileName);

    internal static HashSet<string> BuildExcludedSet(IEnumerable<string>? excludedExes)
    {
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "gearup_booster.exe"
        };
        if (excludedExes != null)
        {
            foreach (string raw in excludedExes)
            {
                foreach (string exe in OptimizerSettings.ParseGameExecutables(raw))
                    excluded.Add(exe);
            }
        }
        return excluded;
    }

    internal static BgThrottleRule[] BuildRules(IEnumerable<(string Executable, int MbpsLimit)> targets,
        IEnumerable<string>? excludedExes = null)
    {
        var excluded = BuildExcludedSet(excludedExes);
        var list = targets
            .Where(t => !string.IsNullOrWhiteSpace(t.Executable) &&
                        t.MbpsLimit is >= 1 and <= 500 &&
                        !excluded.Contains(t.Executable.Trim()))
            .DistinctBy(t => t.Executable.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (list.Length == 0) return Array.Empty<BgThrottleRule>();

        var seenPolicyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rules = new List<BgThrottleRule>(list.Length);
        foreach (var t in list)
        {
            string exe = t.Executable.Trim();
            string clean = new(exe.Where(char.IsLetterOrDigit).ToArray());
            if (clean.Length == 0) clean = "App";
            string pName = Prefix + clean;
            if (!seenPolicyNames.Add(pName)) continue;
            rules.Add(new BgThrottleRule(pName, exe, t.MbpsLimit));
        }
        return rules.ToArray();
    }

    public static IEnumerable<(string Executable, int MbpsLimit)> ParseApps(
        string raw, int mbpsLimit, IEnumerable<string>? excludedExes = null)
    {
        var excluded = BuildExcludedSet(excludedExes);
        return raw.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && s.Length > 4 && !excluded.Contains(s))
            .Select(s => (s, Math.Clamp(mbpsLimit, 1, 500)));
    }

    public async Task<int> ApplyForSession(
        IEnumerable<(string Executable, int MbpsLimit)> targets,
        IEnumerable<string>? excludedExes = null,
        bool blockBackgroundDownloads = true,
        string? profileName = null)
    {
        if (Current != null) await ClearSession().ConfigureAwait(false);

        var rules = BuildRules(targets, excludedExes);
        if (rules.Length == 0 && !blockBackgroundDownloads) return 0;

        if (rules.Length > 0)
            store.Save(FileName, new BgThrottleBackup(rules, false));

        try
        {
            if (rules.Length > 0)
                await backend.CreateThrottles(rules).ConfigureAwait(false);

            return await FinishSession(rules, blockBackgroundDownloads, profileName).ConfigureAwait(false);
        }
        catch (Exception applyError)
        {
            try { await ClearSession().ConfigureAwait(false); }
            catch (Exception restoreError)
            {
                throw new InvalidOperationException($"{applyError.Message} Cần thử lại khôi phục tải nền: {restoreError.Message}", applyError);
            }
            throw;
        }
    }

    internal async Task<int> FinishSession(BgThrottleRule[] rules, bool blockDownloads, string? profileName = null)
    {
        var pending = new BgThrottleBackup(rules, false);
        if (blockDownloads)
        {
            var captured = await backend.CaptureDownloadSuppression(profileName).ConfigureAwait(false);
            if (captured.HasChanges)
            {
                pending = pending with
                {
                    MeteredProfileName = captured.ProfileName,
                    OrigWifiCost = captured.OriginalCost,
                    AppliedMetered = captured.OriginalCost != null,
                    SuspendedBitsIds = captured.BitsIds,
                };
                store.Save(FileName, pending);
                await backend.EnableDownloadSuppression(captured).ConfigureAwait(false);
            }
        }

        if (rules.Length > 0 || pending.AppliedMetered || pending.SuspendedBitsIds is { Length: > 0 })
            store.Save(FileName, pending with { Active = true });

        return rules.Length;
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
        if (backup.Rules.Length > 0)
        {
            await backend.RemoveThrottles(backup.Rules.Select(r => r.PolicyName).ToArray()).ConfigureAwait(false);
            backup = backup with { Rules = Array.Empty<BgThrottleRule>(), Active = false };
            store.Save(FileName, backup);
        }

        if (backup.AppliedMetered || backup.SuspendedBitsIds is { Length: > 0 })
        {
            await backend.DisableDownloadSuppression(
                backup.MeteredProfileName,
                backup.AppliedMetered ? backup.OrigWifiCost : null,
                backup.SuspendedBitsIds).ConfigureAwait(false);
        }

        store.Save<BgThrottleBackup?>(FileName, null);
    }

    public async Task<string?> RecoverIfPending()
    {
        var backup = Current;
        if (backup == null) return null;
        int count = backup.Rules.Length;
        await ClearSession().ConfigureAwait(false);
        return count > 0
            ? $"Đã gỡ {count} giới hạn tải nền (WFR_Limit_*) từ lần chạy trước."
            : "Đã khôi phục cấu hình tải nền Wi-Fi từ lần chạy trước.";
    }

    public void RestoreMeteredSync()
    {
        var backup = Current;
        if (backup == null) return;

        bool meteredRestored = true;
        if (backup.AppliedMetered &&
            !string.IsNullOrWhiteSpace(backup.MeteredProfileName) &&
            !string.IsNullOrWhiteSpace(backup.OrigWifiCost))
        {
            meteredRestored = WindowsBgThrottleBackend.RestoreWlanProfileCost(backup.MeteredProfileName, backup.OrigWifiCost);
        }

        bool hasBits = backup.SuspendedBitsIds is { Length: > 0 };
        if (meteredRestored && !hasBits && backup.Rules.Length == 0)
        {
            store.Save<BgThrottleBackup?>(FileName, null);
        }
        else
        {
            store.Save(FileName, backup with
            {
                Active = false,
                AppliedMetered = backup.AppliedMetered && !meteredRestored
            });
        }
    }
}

sealed class WindowsBgThrottleBackend : IBgThrottleBackend
{
    internal static List<string> BuildCreateThrottleStatements(BgThrottleRule[] rules)
    {
        var lines = new List<string>();
        foreach (var r in rules)
        {
            string p = r.PolicyName.Replace("'", "''");
            string exe = r.Executable.Replace("'", "''");
            long bps = r.MbpsLimit * 1_000_000L;
            lines.Add($"if (Get-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -ErrorAction SilentlyContinue) {{ Remove-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -Confirm:$false -ErrorAction Stop }}");
            lines.Add(
                $"try {{ New-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -AppPathNameMatchCondition '{exe}' -ThrottleRateActionBitsPerSecond {bps} -DSCPAction 8 -NetworkProfile All -ErrorAction Stop | Out-Null }} " +
                $"catch {{ try {{ New-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -AppPathNameMatchCondition '{exe}' -ThrottleRateActionBitsPerSecond {bps} -NetworkProfile All -ErrorAction Stop | Out-Null }} " +
                $"catch {{ New-NetQosPolicy -PolicyStore ActiveStore -Name '{p}' -AppPathNameMatchCondition '{exe}' -ThrottleRateActionBitsPerSecond {bps} -ErrorAction Stop | Out-Null }} }}");
        }
        return lines;
    }

    public async Task CreateThrottles(BgThrottleRule[] rules)
    {
        if (rules.Length == 0) return;
        if (!WifiInfo.IsAdmin)
            throw new InvalidOperationException("Cần quyền Quản trị để giới hạn băng thông ứng dụng nền.");
        var lines = new List<string> { "$ErrorActionPreference='Stop'" };
        lines.AddRange(BuildCreateThrottleStatements(rules));
        await WindowsNicPropertyBackend.RunPowerShell(string.Join("; ", lines), 30).ConfigureAwait(false);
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
        await WindowsNicPropertyBackend.RunPowerShell(string.Join("; ", lines), 25).ConfigureAwait(false);
    }

    public async Task<DownloadSuppressionSnapshot> CaptureDownloadSuppression(string? profileName)
    {
        string? resolvedProfile = string.IsNullOrWhiteSpace(profileName)
            ? ResolveActiveWlanProfileName()
            : profileName.Trim();

        string? origCost = null;
        if (!string.IsNullOrWhiteSpace(resolvedProfile))
        {
            string? currentCost = ReadWlanProfileCostSync(resolvedProfile);
            if (!string.IsNullOrWhiteSpace(currentCost) &&
                !string.Equals(currentCost, "Fixed", StringComparison.OrdinalIgnoreCase))
            {
                origCost = currentCost;
            }
        }

        string[] bitsIds = Array.Empty<string>();
        if (WifiInfo.IsAdmin)
        {
            try
            {
                const string bitsCmd =
                    "$ErrorActionPreference='Stop'; " +
                    "$svc = Get-Service -Name BITS -ErrorAction SilentlyContinue; " +
                    "if ($svc -and $svc.Status -eq 'Running') { " +
                    "Import-Module BitsTransfer; " +
                    "$me = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name; " +
                    "Get-BitsTransfer | Where-Object { " +
                    "$_.JobState -in @('Transferring','Connecting','Queued') -and " +
                    "$_.OwnerAccount -and $_.OwnerAccount -notmatch '^(NT AUTHORITY|BUILTIN)\\\\' -and " +
                    "$_.OwnerAccount -eq $me " +
                    "} | ForEach-Object { $_.JobId.ToString() } " +
                    "}";
                string output = await WindowsNicPropertyBackend.RunPowerShellWithOutput(bitsCmd, 15).ConfigureAwait(false);
                bitsIds = output
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim())
                    .Where(s => Guid.TryParse(s, out _))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch
            {
                bitsIds = Array.Empty<string>();
            }
        }

        return new DownloadSuppressionSnapshot(resolvedProfile, origCost, bitsIds);
    }

    public async Task EnableDownloadSuppression(DownloadSuppressionSnapshot snapshot)
    {
        if (snapshot.ProfileName is { } profile && snapshot.OriginalCost is { } originalCost &&
            string.Equals(ReadWlanProfileCostSync(profile), originalCost, StringComparison.OrdinalIgnoreCase) &&
            !SetWlanProfileCostSync(profile, "Fixed"))
            throw new InvalidOperationException("Không bật được giới hạn dữ liệu trên hồ sơ Wi-Fi.");

        await ChangeSavedBitsJobs(snapshot.BitsIds, resume: false).ConfigureAwait(false);
    }

    public async Task DisableDownloadSuppression(string? profileName, string? origCost, string[]? suspendedBits)
    {
        if (!string.IsNullOrWhiteSpace(profileName) && !string.IsNullOrWhiteSpace(origCost) &&
            !RestoreWlanProfileCost(profileName, origCost))
            throw new InvalidOperationException("Chưa khôi phục được mức giới hạn dữ liệu của hồ sơ Wi-Fi.");

        if (suspendedBits is { Length: > 0 })
            await ChangeSavedBitsJobs(suspendedBits, resume: true).ConfigureAwait(false);
    }

    internal static bool RestoreWlanProfileCost(string profileName, string originalCost)
    {
        var current = ReadWlanProfileCostSync(profileName);
        return current != null && (!string.Equals(current, "Fixed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(current, originalCost, StringComparison.OrdinalIgnoreCase)
            || SetWlanProfileCostSync(profileName, originalCost));
    }

    static async Task ChangeSavedBitsJobs(string[] ids, bool resume)
    {
        if (ids.Length == 0) return;
        if (!WifiInfo.IsAdmin)
            throw new InvalidOperationException("Cần quyền Quản trị để xử lý các tác vụ BITS đã lưu.");

        var validIds = ids.Select(id => "'" + Guid.Parse(id).ToString("D") + "'");
        string stateFilter = resume ? "$_.JobState -eq 'Suspended'" : "$_.JobState -in @('Transferring','Connecting','Queued')";
        string operation = resume ? "Resume-BitsTransfer -BitsJob $_ -Asynchronous" : "Suspend-BitsTransfer -BitsJob $_ -Confirm:$false";
        string cmd =
            "$ErrorActionPreference='Stop'; " +
            "if ((Get-Service -Name BITS).Status -ne 'Running') { throw 'BITS is not running' }; " +
            "Import-Module BitsTransfer; " +
            $"$ids = @({string.Join(",", validIds)}); " +
            $"Get-BitsTransfer | Where-Object {{ $ids -contains $_.JobId.ToString() -and ({stateFilter}) }} | " +
            $"ForEach-Object {{ {operation} | Out-Null }}";
        await WindowsNicPropertyBackend.RunPowerShellWithOutput(cmd, 15).ConfigureAwait(false);
    }

    internal static string? ResolveActiveWlanProfileName()
    {
        try
        {
            var (exit, stdout) = RunNetshSync("wlan show interfaces");
            if (exit != 0 || string.IsNullOrWhiteSpace(stdout)) return null;
            foreach (string rawLine in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = rawLine.IndexOf(':');
                if (colon <= 0) continue;
                string key = rawLine[..colon].Trim();
                if (key.Equals("Profile", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Hồ sơ", StringComparison.OrdinalIgnoreCase))
                {
                    string val = rawLine[(colon + 1)..].Trim();
                    if (!string.IsNullOrEmpty(val)) return val;
                }
            }
        }
        catch { }
        return null;
    }

    static string? ReadWlanProfileCostSync(string profileName)
    {
        try
        {
            string safe = profileName.Replace("\"", "");
            if (string.IsNullOrWhiteSpace(safe)) return null;
            var (exit, stdout) = RunNetshSync($"wlan show profile name=\"{safe}\"");
            if (exit != 0 || string.IsNullOrWhiteSpace(stdout)) return null;
            foreach (string rawLine in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = rawLine.IndexOf(':');
                if (colon <= 0) continue;
                string key = rawLine[..colon].Trim();
                if (!key.Equals("Cost", StringComparison.OrdinalIgnoreCase) &&
                    !key.Equals("Chi phí", StringComparison.OrdinalIgnoreCase))
                    continue;
                string val = rawLine[(colon + 1)..].Trim();
                if (val.Equals("Unrestricted", StringComparison.OrdinalIgnoreCase) ||
                    val.Contains("Không giới hạn", StringComparison.OrdinalIgnoreCase))
                    return "Unrestricted";
                if (val.Equals("Fixed", StringComparison.OrdinalIgnoreCase) ||
                    val.Contains("Cố định", StringComparison.OrdinalIgnoreCase))
                    return "Fixed";
                if (val.Equals("Variable", StringComparison.OrdinalIgnoreCase) ||
                    val.Contains("Biến đổi", StringComparison.OrdinalIgnoreCase))
                    return "Variable";
                if (val.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                    val.Contains("Mặc định", StringComparison.OrdinalIgnoreCase))
                    return "Default";
            }
        }
        catch { }
        return null;
    }

    internal static bool SetWlanProfileCostSync(string profileName, string cost)
    {
        string normalizedCost = cost switch
        {
            _ when cost.Equals("Unrestricted", StringComparison.OrdinalIgnoreCase) => "Unrestricted",
            _ when cost.Equals("Fixed", StringComparison.OrdinalIgnoreCase) => "Fixed",
            _ when cost.Equals("Variable", StringComparison.OrdinalIgnoreCase) => "Variable",
            _ when cost.Equals("Default", StringComparison.OrdinalIgnoreCase) => "Default",
            _ => ""
        };
        if (normalizedCost.Length == 0) return false;
        string safe = profileName.Replace("\"", "");
        if (string.IsNullOrWhiteSpace(safe)) return false;

        try
        {
            var (exit, _) = RunNetshSync($"wlan set profileparameter name=\"{safe}\" cost={normalizedCost}");
            return exit == 0;
        }
        catch
        {
            return false;
        }
    }

    static (int ExitCode, string Output) RunNetshSync(string args)
    {
        var start = new ProcessStartInfo("netsh", args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        using var proc = Process.Start(start);
        if (proc == null) return (-1, "");
        string stdout = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(4000);
        return (proc.HasExited ? proc.ExitCode : -1, stdout);
    }
}
