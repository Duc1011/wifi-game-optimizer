using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WiFiGameOptimizer;

record NicProperty(string Keyword, string DisplayName, string CurrentValue, string CurrentDisplay,
    Dictionary<string, string> Options);

record NicRecommendation(string Keyword, string DisplayName, string CurrentValue, string CurrentDisplay,
    string RecommendedValue, string RecommendedDisplay, string Reason, bool AlreadyOptimal);

record NicRscState(bool Ipv4Enabled, bool Ipv6Enabled);

record NicBackup(Guid AdapterId, string AdapterName, Dictionary<string, string> OriginalValues, bool Verified,
    bool? OrigRscIPv4 = null, bool? OrigRscIPv6 = null, bool AppliedRsc = false);

interface INicPropertyBackend
{
    NicProperty[] ReadProperties(Guid adapterId);
    Task WriteProperties(Guid adapterId, Dictionary<string, string> values);
    Task<bool> VerifyGatewayReachable(Guid adapterId, string gateway, int timeoutSeconds);
    NicRscState? ReadRscState(Guid adapterId) => null;
    Task WriteRscState(Guid adapterId, bool ipv4, bool ipv6) => Task.CompletedTask;
}

sealed class WifiAdapterTuner
{
    const string FileName = "nic-backup.json";
    readonly StateStore store;
    readonly INicPropertyBackend backend;

    public WifiAdapterTuner(StateStore store, INicPropertyBackend backend)
    {
        this.store = store;
        this.backend = backend;
    }

    public NicBackup? Backup => store.Load<NicBackup>(FileName);

    public NicProperty[] Read(Guid adapterId) => backend.ReadProperties(adapterId);

    public bool NeedsRscDisable(Guid adapterId)
    {
        try
        {
            var rsc = backend.ReadRscState(adapterId);
            return rsc is { } s && (s.Ipv4Enabled || s.Ipv6Enabled);
        }
        catch { return false; }
    }

    public static NicRecommendation[] Recommend(NicProperty[] props)
    {
        var list = new List<NicRecommendation>();
        foreach (var p in props)
        {
            if (p.Options.Count == 0) continue;
            string kw = p.Keyword;
            string dn = p.DisplayName;

            if (Matches(kw, dn, "PreferBand", "PreferredBand", "RoamingPreferredBandType", "BandPreference"))
            {
                var opt = Pick(p.Options, "5g", "5 ghz", "5g first", "prefer 5g")
                    ?? Pick(p.Options, "6g", "6 ghz");
                AddIfValid(opt, "Ưu tiên băng tần 5 GHz (ổn định hơn 2,4 GHz cho game).");
            }
            else if (Matches(kw, dn, "RegRoamLevel", "RoamAggressiveness", "RoamingAggressiveness", "RoamingSensitivityLevel", "RoamTrigger"))
            {
                var opt = Pick(p.Options, "lowest", "2. lowest")
                    ?? Pick(p.Options, "medium-low", "low")
                    ?? Pick(p.Options, "disable");
                AddIfValid(opt, "Giảm nhảy AP giữa trận khi ngồi chơi cố định.");
            }
            else if (Matches(kw, dn, "MIMOPowerSaveMode", "SmpsMode", "DynamicMimoPowerSave"))
            {
                var opt = Pick(p.Options, "no smps", "disabled", "disable");
                AddIfValid(opt, "Giữ đủ luồng MIMO liên tục, tránh trễ đánh thức.");
            }
            else if (Matches(kw, dn, "LpsEn", "PowerSavingMode", "PowerSaveMode", "UapsdEnabled", "uAPSDSupport", "UapsdCapable", "MinimumPowerConsumption", "*PowerSave"))
            {
                var opt = Pick(p.Options, "disabled", "disable", "off")
                    ?? Pick(p.Options, "low");
                AddIfValid(opt, "Giảm tiết kiệm điện radio để tránh jitter.");
            }
            else if (Matches(kw, dn, "TransmitPower", "TxPowerLevel"))
            {
                var opt = Pick(p.Options, "highest", "5. highest", "100%", "max");
                AddIfValid(opt, "Giữ công suất phát ổn định tối đa.");
            }
            else if (Matches(kw, dn, "*PacketCoalescing", "PacketCoalescing", "D0PacketCoalescing"))
            {
                var opt = Pick(p.Options, "disabled", "disable", "off");
                AddIfValid(opt, "Tắt gom gói để gửi gói game ngay lập tức.");
            }
            else if (Matches(kw, dn, "MCCSup"))
            {
                var opt = Pick(p.Options, "disabled", "disable", "0");
                AddIfValid(opt, "Tránh card tự chuyển kênh khi không dùng Wi-Fi Direct.");
            }

            void AddIfValid((string Key, string Display)? target, string reason)
            {
                if (target is not { } rec) return;
                bool optimal = string.Equals(p.CurrentValue, rec.Key, StringComparison.OrdinalIgnoreCase);
                list.Add(new(p.Keyword, p.DisplayName, p.CurrentValue, p.CurrentDisplay, rec.Key, rec.Display, reason, optimal));
            }
        }
        return list.OrderBy(r => r.AlreadyOptimal).ThenBy(r => r.DisplayName).ToArray();
    }

    static bool Matches(string keyword, string display, params string[] patterns) =>
        patterns.Any(pat => keyword.Contains(pat, StringComparison.OrdinalIgnoreCase) ||
            display.Contains(pat, StringComparison.OrdinalIgnoreCase));

    static (string Key, string Display)? Pick(Dictionary<string, string> options, params string[] terms)
    {
        foreach (var term in terms)
        {
            foreach (var kv in options)
            {
                if (kv.Value.Contains(term, StringComparison.OrdinalIgnoreCase))
                    return (kv.Key, kv.Value);
            }
        }
        return null;
    }

    public async Task<int> Apply(WifiAdapter wifi, NicRecommendation[] targets)
    {
        var toApply = targets.Where(t => !t.AlreadyOptimal).ToArray();
        NicRscState? rsc = null;
        try { rsc = backend.ReadRscState(wifi.Id); }
        catch { rsc = null; }
        bool needRsc = rsc is { } rs && (rs.Ipv4Enabled || rs.Ipv6Enabled);

        if (toApply.Length == 0 && !needRsc) return 0;

        var previousBackup = Backup;
        if (previousBackup != null && previousBackup.AdapterId != wifi.Id)
            throw new InvalidOperationException($"Hãy khôi phục Driver Wi-Fi của {previousBackup.AdapterName} trước khi tối ưu adapter khác.");

        var origMap = previousBackup != null
            ? new Dictionary<string, string>(previousBackup.OriginalValues, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var applyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var beforeAttempt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (toApply.Length > 0)
        {
            var currentProps = backend.ReadProperties(wifi.Id);
            foreach (var rec in toApply)
            {
                var cur = currentProps.FirstOrDefault(p => p.Keyword.Equals(rec.Keyword, StringComparison.OrdinalIgnoreCase));
                if (cur == null) continue;
                if (!origMap.ContainsKey(cur.Keyword)) origMap[cur.Keyword] = cur.CurrentValue;
                beforeAttempt[cur.Keyword] = cur.CurrentValue;
                applyMap[cur.Keyword] = rec.RecommendedValue;
            }
        }

        if (toApply.Length > 0 && applyMap.Count == 0 && !needRsc)
            throw new InvalidOperationException("Không tìm thấy thông số tương ứng trên Wi-Fi adapter.");

        bool prevAppliedRsc = previousBackup?.AppliedRsc == true;
        bool? origRscV4 = prevAppliedRsc ? previousBackup!.OrigRscIPv4 : rsc?.Ipv4Enabled;
        bool? origRscV6 = prevAppliedRsc ? previousBackup!.OrigRscIPv6 : rsc?.Ipv6Enabled;

        store.Save(FileName, new NicBackup(wifi.Id, wifi.Name, origMap, false,
            prevAppliedRsc || needRsc ? origRscV4 : null,
            prevAppliedRsc || needRsc ? origRscV6 : null,
            prevAppliedRsc || needRsc));

        bool wroteProps = false;
        bool wroteRsc = false;
        bool attemptedProps = false;
        bool attemptedRsc = false;
        try
        {
            if (applyMap.Count > 0)
            {
                attemptedProps = true;
                await backend.WriteProperties(wifi.Id, applyMap).ConfigureAwait(false);
                wroteProps = true;
            }

            if (needRsc)
            {
                try
                {
                    attemptedRsc = true;
                    await backend.WriteRscState(wifi.Id, false, false).ConfigureAwait(false);
                    wroteRsc = true;
                }
                catch (NotSupportedException)
                {
                    attemptedRsc = false;
                }
            }

            if (!wroteProps && !wroteRsc)
            {
                store.Save(FileName, previousBackup);
                return 0;
            }

            bool reachable = string.IsNullOrEmpty(wifi.Gateway) ||
                await backend.VerifyGatewayReachable(wifi.Id, wifi.Gateway, 15).ConfigureAwait(false);
            if (!reachable)
                throw new InvalidOperationException("Wi-Fi không thông tới Gateway sau khi đổi thông số driver.");

            bool finalAppliedRsc = prevAppliedRsc || wroteRsc;
            store.Save(FileName, new NicBackup(wifi.Id, wifi.Name, origMap, true,
                finalAppliedRsc ? origRscV4 : null,
                finalAppliedRsc ? origRscV6 : null,
                finalAppliedRsc));
            return applyMap.Count + (wroteRsc ? 1 : 0);
        }
        catch (Exception ex)
        {
            try
            {
                if (attemptedProps)
                {
                    var observed = backend.ReadProperties(wifi.Id)
                        .ToDictionary(p => p.Keyword, p => p.CurrentValue, StringComparer.OrdinalIgnoreCase);
                    var undo = beforeAttempt.Where(p => !observed.TryGetValue(p.Key, out string? value) || value != p.Value)
                        .ToDictionary(StringComparer.OrdinalIgnoreCase);
                    if (undo.Count > 0)
                        await backend.WriteProperties(wifi.Id, undo).ConfigureAwait(false);
                }

                if (attemptedRsc && rsc is { } beforeRsc && backend.ReadRscState(wifi.Id) != beforeRsc)
                    await backend.WriteRscState(wifi.Id, beforeRsc.Ipv4Enabled, beforeRsc.Ipv6Enabled).ConfigureAwait(false);

                store.Save(FileName, previousBackup);
            }
            catch (Exception rb)
            {
                throw new InvalidOperationException($"{ex.Message} Lỗi khi tự hoàn tác driver: {rb.Message}", ex);
            }
            throw new InvalidOperationException($"{ex.Message} Đã tự động hoàn tác thông số driver gốc.", ex);
        }
    }

    public async Task Restore()
    {
        var backup = Backup;
        if (backup == null) return;
        if (backup.OriginalValues.Count > 0)
        {
            await backend.WriteProperties(backup.AdapterId, backup.OriginalValues).ConfigureAwait(false);
            if (backup.AppliedRsc)
                store.Save(FileName, backup with { OriginalValues = new(), Verified = false });
        }
        if (backup.AppliedRsc && backup.OrigRscIPv4 is { } v4 && backup.OrigRscIPv6 is { } v6)
            await backend.WriteRscState(backup.AdapterId, v4, v6).ConfigureAwait(false);
        store.Save<NicBackup?>(FileName, null);
    }

    public async Task<string?> RecoverIfPending()
    {
        var backup = Backup;
        if (backup is not { Verified: false }) return null;
        await Restore().ConfigureAwait(false);
        return "Đã hoàn tác thay đổi Driver Wi-Fi chưa hoàn tất từ lần chạy trước.";
    }
}

sealed class WindowsNicPropertyBackend : INicPropertyBackend
{
    const string NetClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    public NicProperty[] ReadProperties(Guid adapterId)
    {
        using var classKey = Registry.LocalMachine.OpenSubKey(NetClassKey);
        if (classKey == null) return Array.Empty<NicProperty>();

        string targetGuid = adapterId.ToString("B");
        foreach (string subName in classKey.GetSubKeyNames())
        {
            using var devKey = classKey.OpenSubKey(subName);
            if (devKey == null) continue;
            if (!string.Equals(devKey.GetValue("NetCfgInstanceId") as string, targetGuid, StringComparison.OrdinalIgnoreCase))
                continue;

            using var paramsKey = devKey.OpenSubKey(@"Ndi\params");
            if (paramsKey == null) return Array.Empty<NicProperty>();

            var props = new List<NicProperty>();
            foreach (string kw in paramsKey.GetSubKeyNames())
            {
                using var pKey = paramsKey.OpenSubKey(kw);
                if (pKey == null) continue;
                string displayName = pKey.GetValue("ParamDesc") as string ?? kw;
                string currentVal = Convert.ToString(devKey.GetValue(kw)) ?? Convert.ToString(pKey.GetValue("default")) ?? "";
                var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                using var enumKey = pKey.OpenSubKey("enum");
                if (enumKey != null)
                {
                    foreach (string optKey in enumKey.GetValueNames())
                    {
                        string optVal = Convert.ToString(enumKey.GetValue(optKey)) ?? optKey;
                        options[optKey] = optVal;
                    }
                }
                string currentDisplay = options.TryGetValue(currentVal, out var disp) ? disp : currentVal;
                props.Add(new(kw, displayName, currentVal, currentDisplay, options));
            }
            return props.OrderBy(p => p.DisplayName).ToArray();
        }
        return Array.Empty<NicProperty>();
    }

    public async Task WriteProperties(Guid adapterId, Dictionary<string, string> values)
    {
        if (!WifiInfo.IsAdmin)
            throw new InvalidOperationException("Cần mở ứng dụng với quyền Quản trị (Administrator) để chỉnh driver Wi-Fi.");
        if (values.Count == 0) return;

        var lines = new List<string>
        {
            "$ErrorActionPreference='Stop'",
            $"$a = Get-NetAdapter | Where-Object {{ [guid]$_.InterfaceGuid -eq [guid]'{adapterId:D}' }} | Select-Object -First 1",
            "if (!$a) { throw 'Không tìm thấy Wi-Fi adapter theo GUID.' }"
        };
        foreach (var (kw, val) in values)
        {
            string k = kw.Replace("'", "''");
            string v = val.Replace("'", "''");
            lines.Add($"Set-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '{k}' -RegistryValue '{v}' -NoRestart");
        }
        lines.Add("Restart-NetAdapter -Name $a.Name -Confirm:$false");

        await RunPowerShell(string.Join("; ", lines), 35).ConfigureAwait(false);
    }

    public NicRscState? ReadRscState(Guid adapterId)
    {
        try
        {
            string cmd =
                "$ErrorActionPreference='Stop'; " +
                $"$a = Get-NetAdapter | Where-Object {{ [guid]$_.InterfaceGuid -eq [guid]'{adapterId:D}' }} | Select-Object -First 1; " +
                "if (!$a) { return }; " +
                "$r = Get-NetAdapterRsc -Name $a.Name -ErrorAction Stop | Select-Object -First 1; " +
                "if ($r) { \"$($r.IPv4Enabled),$($r.IPv6Enabled)\" }";
            string output = RunPowerShellWithOutput(cmd, 15).GetAwaiter().GetResult().Trim();
            if (string.IsNullOrWhiteSpace(output)) return null;
            var parts = output.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length >= 2 &&
                bool.TryParse(parts[0], out bool v4) &&
                bool.TryParse(parts[1], out bool v6))
            {
                return new NicRscState(v4, v6);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    public async Task WriteRscState(Guid adapterId, bool ipv4, bool ipv6)
    {
        if (!WifiInfo.IsAdmin)
            throw new InvalidOperationException("Cần mở ứng dụng với quyền Quản trị (Administrator) để chỉnh RSC trên driver Wi-Fi.");

        var lines = new List<string>
        {
            "$ErrorActionPreference='Stop'",
            $"$a = Get-NetAdapter | Where-Object {{ [guid]$_.InterfaceGuid -eq [guid]'{adapterId:D}' }} | Select-Object -First 1",
            "if (!$a) { throw 'Không tìm thấy Wi-Fi adapter theo GUID.' }"
        };

        if (!ipv4 && !ipv6)
        {
            lines.Add("Disable-NetAdapterRsc -Name $a.Name -IPv4 -IPv6 -ErrorAction Stop");
        }
        else if (ipv4 && ipv6)
        {
            lines.Add("Enable-NetAdapterRsc -Name $a.Name -IPv4 -IPv6 -ErrorAction Stop");
        }
        else
        {
            lines.Add(ipv4
                ? "Enable-NetAdapterRsc -Name $a.Name -IPv4 -ErrorAction Stop"
                : "Disable-NetAdapterRsc -Name $a.Name -IPv4 -ErrorAction Stop");
            lines.Add(ipv6
                ? "Enable-NetAdapterRsc -Name $a.Name -IPv6 -ErrorAction Stop"
                : "Disable-NetAdapterRsc -Name $a.Name -IPv6 -ErrorAction Stop");
        }

        try
        {
            await RunPowerShell(string.Join("; ", lines), 20).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex) when (IsRscUnsupported(ex.Message))
        {
            throw new NotSupportedException("Adapter không hỗ trợ cấu hình RSC.", ex);
        }
    }

    static bool IsRscUnsupported(string message) =>
        message.Contains("not supported", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("notsupported", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("không hỗ trợ", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("0x8004100c", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("invalid class", StringComparison.OrdinalIgnoreCase);

    public async Task<bool> VerifyGatewayReachable(Guid adapterId, string gateway, int timeoutSeconds)
    {
        if (string.IsNullOrWhiteSpace(gateway)) return true;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var wifi = WifiInfo.FindWifi();
            if (wifi != null && wifi.Id == adapterId && WifiInfo.PingGateway(wifi.Address, gateway))
                return true;
            await Task.Delay(1000).ConfigureAwait(false);
        }
        return false;
    }

    internal static async Task RunPowerShell(string command, int timeoutSec) =>
        await RunPowerShellWithOutput(command, timeoutSec).ConfigureAwait(false);

    internal static async Task<string> RunPowerShellWithOutput(string command, int timeoutSec)
    {
        var ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(ps)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        string wrapped = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; " + command;
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", wrapped })
            start.ArgumentList.Add(arg);
        using var proc = Process.Start(start) ?? throw new InvalidOperationException("Không khởi chạy được PowerShell.");
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        try { await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (!proc.HasExited) proc.Kill();
            await proc.WaitForExitAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Lệnh cấu hình Windows xử lý quá lâu.");
        }
        string stdout = await outTask.ConfigureAwait(false);
        string stderr = await errTask.ConfigureAwait(false);
        if (proc.ExitCode != 0)
            throw new InvalidOperationException(CleanPowerShellError(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr));
        return stdout;
    }

    static string CleanPowerShellError(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Lệnh cấu hình Windows thất bại.";
        var lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 &&
                !l.StartsWith("At line:", StringComparison.OrdinalIgnoreCase) &&
                !l.StartsWith("+ ", StringComparison.Ordinal))
            .ToArray();
        return lines.Length > 0 ? lines[0] : raw.Trim();
    }
}
