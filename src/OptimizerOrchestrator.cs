using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WiFiGameOptimizer;

record OptimizationResult(bool HasErrors, string Summary);

sealed class OptimizerOrchestrator
{
    readonly SemaphoreSlim opLock = new(1, 1);

    public WifiGameMode GameMode { get; }
    public WifiAdapterTuner NicTuner { get; }
    public GameQos Qos { get; }
    public BackgroundThrottleManager Throttle { get; }
    public bool IsThrottlePaused { get; private set; }

    public OptimizerOrchestrator(
        StateStore store,
        IWifiRuntimeBackend runtimeBackend,
        INicPropertyBackend nicBackend,
        IGameQosBackend qosBackend,
        IBgThrottleBackend throttleBackend)
    {
        GameMode = new(store, runtimeBackend);
        NicTuner = new(store, nicBackend);
        Qos = new(store, qosBackend);
        Throttle = new(store, throttleBackend);
    }

    public bool IsSessionActive => GameMode.Pending?.Active == true || Throttle.Current?.Active == true;

    public async Task<OptimizationResult> EnableAll(
        WifiAdapter wifi,
        OptimizerSettings settings,
        Action<string>? progress = null,
        bool allowAdapterRestart = true)
    {
        await opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            IsThrottlePaused = false;
            var applied = new List<string>();
            var errors = new List<string>();

            if (settings.AutoGameMode)
            {
                try
                {
                    progress?.Invoke("Đang bật Wi-Fi Game Mode…");
                    string gmMsg = GameMode.Enable(wifi);
                    applied.Add("Game Mode (" + gmMsg + ")");
                }
                catch (Exception ex) { errors.Add("Game Mode: " + ex.Message); }
            }

            if (settings.AutoDriver)
            {
                if (!allowAdapterRestart)
                {
                    applied.Add("Driver (bỏ qua chỉnh/restart card vì Game/GearUP đang chạy)");
                }
                else
                {
                    try
                    {
                        var recs = WifiAdapterTuner.Recommend(NicTuner.Read(wifi.Id));
                        int needCount = recs.Count(r => !r.AlreadyOptimal);
                        bool needRsc = NicTuner.NeedsRscDisable(wifi.Id);
                        if (needCount > 0 || needRsc)
                        {
                            progress?.Invoke(needCount > 0
                                ? $"Đang tối ưu {needCount} thông số Driver Wi-Fi (card sẽ khởi động lại nhanh)…"
                                : "Đang tắt Wi-Fi WDI RSC giảm jitter…");
                            int changed = await NicTuner.Apply(wifi, recs).ConfigureAwait(false);
                            applied.Add($"Driver ({changed} mục)");
                            // Re-apply WLAN Game Mode handle if adapter restarted during driver apply.
                            if (settings.AutoGameMode && needCount > 0)
                            {
                                GameMode.Disable();
                                GameMode.Enable(wifi);
                            }
                        }
                        else
                        {
                            applied.Add("Driver (đã tối ưu sẵn)");
                        }
                    }
                    catch (Exception ex) { errors.Add("Driver: " + ex.Message); }
                }
            }

            var games = OptimizerSettings.ParseGameExecutables(settings.GameExecutable);
            bool runQos = settings.AutoDscp && games.Length > 0;
            string primaryGame = games.Length > 0 ? games[0] : settings.GameExecutable;
            var extraQosGames = games.Skip(1).ToList();
            if (settings.AutoDscpGearUp) extraQosGames.Add("gearup_booster.exe");

            string[] excludedForThrottle = games.Concat(new[] { "gearup_booster.exe" }).ToArray();
            var throttleTargets = settings.AutoBgThrottle
                ? BackgroundThrottleManager.ParseApps(settings.ThrottleApps, settings.ThrottleMbps, excludedForThrottle).ToArray()
                : Array.Empty<(string Executable, int MbpsLimit)>();
            bool runThrottle = settings.AutoBgThrottle &&
                (throttleTargets.Length > 0 || settings.BlockBackgroundDownloadsInSession);

            if (runQos && runThrottle &&
                Qos.Backend is WindowsGameQosBackend &&
                Throttle.Backend is WindowsBgThrottleBackend)
            {
                await ApplyCombinedSessionCoreAsync(
                    primaryGame,
                    extraQosGames.ToArray(),
                    settings.DscpValue,
                    settings.AutoDscpGearUp,
                    throttleTargets,
                    excludedForThrottle,
                    settings.BlockBackgroundDownloadsInSession,
                    null,
                    progress,
                    applied,
                    errors).ConfigureAwait(false);
            }
            else
            {
                if (runQos)
                {
                    try
                    {
                        string targetLabel = settings.AutoDscpGearUp ? $"{primaryGame} + GearUP" : primaryGame;
                        progress?.Invoke($"Đang bật ưu tiên DSCP {settings.DscpValue} cho {targetLabel}…");
                        await Qos.Apply(primaryGame, settings.DscpValue, extraQosGames.ToArray()).ConfigureAwait(false);
                        applied.Add($"DSCP {settings.DscpValue} ({targetLabel})");
                    }
                    catch (Exception ex) { errors.Add("DSCP: " + ex.Message); }
                }

                if (runThrottle)
                {
                    try
                    {
                        progress?.Invoke(throttleTargets.Length > 0
                            ? $"Đang giới hạn {throttleTargets.Length} ứng dụng nền ({settings.ThrottleMbps} Mb/s)…"
                            : "Đang chặn tải nền Windows trong phiên chơi…");
                        int n = await Throttle.ApplyForSession(
                            throttleTargets,
                            excludedForThrottle,
                            settings.BlockBackgroundDownloadsInSession).ConfigureAwait(false);
                        applied.Add(n > 0 ? $"Giới hạn nền ({n} app)" : "Chặn tải nền phiên");
                    }
                    catch (Exception ex) { errors.Add("Giới hạn nền: " + ex.Message); }
                }
            }

            if (applied.Count == 0 && errors.Count == 0)
                return new(false, "Chưa chọn mục tối ưu nào.");
            if (errors.Count == 0)
                return new(false, "ĐÃ BẬT TỐI ƯU: " + string.Join(" · ", applied));
            if (applied.Count > 0)
                return new(true, "Đã bật một phần (" + string.Join(" · ", applied) + ") · Lỗi: " + string.Join("; ", errors));
            return new(true, "Lỗi: " + string.Join("; ", errors));
        }
        finally
        {
            opLock.Release();
        }
    }

    internal async Task<OptimizationResult> ApplyCombinedSessionAsync(
        OptimizerSettings settings,
        Func<string, int, Task<string>>? batchRunner = null,
        Action<string>? progress = null)
    {
        await opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var applied = new List<string>();
            var errors = new List<string>();
            var games = OptimizerSettings.ParseGameExecutables(settings.GameExecutable);
            string primaryGame = games.Length > 0 ? games[0] : settings.GameExecutable;
            var extraQosGames = games.Skip(1).ToList();
            if (settings.AutoDscpGearUp) extraQosGames.Add("gearup_booster.exe");
            string[] excludedForThrottle = games.Concat(new[] { "gearup_booster.exe" }).ToArray();
            var throttleTargets = BackgroundThrottleManager.ParseApps(settings.ThrottleApps, settings.ThrottleMbps, excludedForThrottle).ToArray();

            await ApplyCombinedSessionCoreAsync(
                primaryGame,
                extraQosGames.ToArray(),
                settings.DscpValue,
                settings.AutoDscpGearUp,
                throttleTargets,
                excludedForThrottle,
                settings.BlockBackgroundDownloadsInSession,
                batchRunner,
                progress,
                applied,
                errors).ConfigureAwait(false);

            if (errors.Count == 0)
                return new(false, "ĐÃ BẬT TỐI ƯU: " + string.Join(" · ", applied));
            if (applied.Count > 0)
                return new(true, "Đã bật một phần (" + string.Join(" · ", applied) + ") · Lỗi: " + string.Join("; ", errors));
            return new(true, "Lỗi: " + string.Join("; ", errors));
        }
        finally
        {
            opLock.Release();
        }
    }

    async Task ApplyCombinedSessionCoreAsync(
        string primaryGame,
        string[] extraQosGames,
        int dscp,
        bool includeGearUpLabel,
        (string Executable, int MbpsLimit)[] throttleTargets,
        string[] excludedForThrottle,
        bool blockDownloads,
        Func<string, int, Task<string>>? batchRunner,
        Action<string>? progress,
        List<string> applied,
        List<string> errors)
    {
        string targetLabel = includeGearUpLabel ? $"{primaryGame} + GearUP" : primaryGame;
        var qosEntries = GameQos.BuildEntries(primaryGame, extraQosGames);
        var rules = BackgroundThrottleManager.BuildRules(throttleTargets, excludedForThrottle);

        bool qosValid = dscp is 46 or 34 && qosEntries.Length > 0;
        bool qosAlreadyOk = qosValid && await Qos.IsAlreadyApplied(qosEntries, dscp).ConfigureAwait(false);

        if (!qosValid || qosAlreadyOk || rules.Length == 0)
        {
            if (qosAlreadyOk)
            {
                applied.Add($"DSCP {dscp} ({targetLabel})");
            }
            else
            {
                try
                {
                    progress?.Invoke($"Đang bật ưu tiên DSCP {dscp} cho {targetLabel}…");
                    await Qos.Apply(primaryGame, dscp, extraQosGames).ConfigureAwait(false);
                    applied.Add($"DSCP {dscp} ({targetLabel})");
                }
                catch (Exception ex) { errors.Add("DSCP: " + ex.Message); }
            }

            try
            {
                progress?.Invoke(rules.Length > 0
                    ? $"Đang giới hạn {rules.Length} ứng dụng nền…"
                    : "Đang chặn tải nền Windows trong phiên chơi…");
                int n = await Throttle.ApplyForSession(throttleTargets, excludedForThrottle, blockDownloads).ConfigureAwait(false);
                applied.Add(n > 0 ? $"Giới hạn nền ({n} app)" : "Chặn tải nền phiên");
            }
            catch (Exception ex) { errors.Add("Giới hạn nền: " + ex.Message); }
            return;
        }

        if (batchRunner == null && !WifiInfo.IsAdmin)
        {
            const string adminErr = "Cần mở ứng dụng với quyền Quản trị để cấu hình QoS / Giới hạn nền.";
            errors.Add("DSCP: " + adminErr);
            errors.Add("Giới hạn nền: " + adminErr);
            return;
        }

        progress?.Invoke($"Đang bật DSCP {dscp} + giới hạn {rules.Length} ứng dụng nền…");

        if (Qos.Current != null)
        {
            var old = Qos.Current;
            var oldNames = new[] { old.PolicyName }.Concat(old.ExtraPolicyNames ?? Array.Empty<string>()).ToArray();
            try
            {
                await Qos.Backend.RemovePolicies(oldNames, GameQos.ResolveStore(old.PolicyStore)).ConfigureAwait(false);
            }
            catch { }
            Qos.Store.Save<GameQosBackup?>(GameQos.FileName, null);
        }
        if (Throttle.Current != null)
        {
            try { await Throttle.ClearSession().ConfigureAwait(false); }
            catch { }
        }

        string[] qosExtraNames = qosEntries.Skip(1).Select(e => e.PolicyName).ToArray();
        string? origNla = Qos.Backend.ReadNlaDisabled();
        bool modifyNla = origNla != "1";
        var existingNla = Qos.PendingNla;
        bool createdNlaBackup = false;
        string? effectiveOrigNla = existingNla != null ? existingNla.OriginalNlaValue : origNla;
        bool effectiveModifiedNla = existingNla != null || modifyNla;

        var qosPreBackup = new GameQosBackup(
            qosEntries[0].PolicyName,
            qosEntries[0].Executable,
            dscp,
            effectiveModifiedNla,
            effectiveOrigNla,
            false,
            "ActiveStore",
            qosExtraNames.Length > 0 ? qosExtraNames : null);
        Qos.Store.Save(GameQos.FileName, qosPreBackup);

        if (modifyNla)
        {
            try
            {
                if (existingNla == null)
                {
                    Qos.Store.Save(GameQos.NlaFileName, new NlaBackup(origNla));
                    createdNlaBackup = true;
                }
                Qos.Backend.WriteNlaDisabled("1");
            }
            catch (Exception ex)
            {
                Qos.Store.Save<GameQosBackup?>(GameQos.FileName, null);
                if (createdNlaBackup) Qos.Store.Save<NlaBackup?>(GameQos.NlaFileName, null);
                errors.Add("DSCP: " + ex.Message);
                try
                {
                    int n = await Throttle.ApplyForSession(throttleTargets, excludedForThrottle, blockDownloads).ConfigureAwait(false);
                    applied.Add(n > 0 ? $"Giới hạn nền ({n} app)" : "Chặn tải nền phiên");
                }
                catch (Exception tex) { errors.Add("Giới hạn nền: " + tex.Message); }
                return;
            }
        }

        Throttle.Store.Save(BackgroundThrottleManager.FileName, new BgThrottleBackup(rules, false));

        var qosStmts = string.Join("; ", WindowsGameQosBackend.BuildCreatePolicyStatements(qosEntries, dscp));
        var throttleStmts = string.Join("; ", WindowsBgThrottleBackend.BuildCreateThrottleStatements(rules));
        string script =
            "$ErrorActionPreference='Continue'; " +
            $"try {{ {qosStmts}; Write-Output 'QOS_OK' }} catch {{ Write-Output ('QOS_ERR:' + $_.Exception.Message) }}; " +
            $"try {{ {throttleStmts}; Write-Output 'THROTTLE_OK' }} catch {{ Write-Output ('THROTTLE_ERR:' + $_.Exception.Message) }}";

        bool qosOk = false;
        bool throttleOk = false;
        string? qosErr = null;
        string? throttleErr = null;

        try
        {
            var runner = batchRunner ?? WindowsNicPropertyBackend.RunPowerShellWithOutput;
            string output = await runner(script, 35).ConfigureAwait(false);
            var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .ToArray();
            qosOk = lines.Any(l => l.Equals("QOS_OK", StringComparison.Ordinal));
            qosErr = lines.FirstOrDefault(l => l.StartsWith("QOS_ERR:", StringComparison.Ordinal))?["QOS_ERR:".Length..];
            throttleOk = lines.Any(l => l.Equals("THROTTLE_OK", StringComparison.Ordinal));
            throttleErr = lines.FirstOrDefault(l => l.StartsWith("THROTTLE_ERR:", StringComparison.Ordinal))?["THROTTLE_ERR:".Length..];
        }
        catch (Exception ex)
        {
            qosErr = ex.Message;
            throttleErr = ex.Message;
        }

        if (qosOk)
        {
            Qos.Store.Save(GameQos.FileName, qosPreBackup with { Active = true, PolicyStore = "ActiveStore" });
            applied.Add($"DSCP {dscp} ({targetLabel})");
        }
        else
        {
            try
            {
                if (modifyNla) Qos.Backend.WriteNlaDisabled(origNla);
                if (createdNlaBackup) Qos.Store.Save<NlaBackup?>(GameQos.NlaFileName, null);
            }
            catch { }
            Qos.Store.Save<GameQosBackup?>(GameQos.FileName, null);
            errors.Add("DSCP: " + (string.IsNullOrWhiteSpace(qosErr) ? "Không tạo được QoS policy." : qosErr));
        }

        if (throttleOk)
        {
            string? resolvedProfile = blockDownloads
                ? (Throttle.Backend is WindowsBgThrottleBackend ? WindowsBgThrottleBackend.ResolveActiveWlanProfileName() : null)
                : null;
            string? origCost = null;
            string[] suspendedBits = Array.Empty<string>();
            if (blockDownloads)
            {
                try
                {
                    (origCost, suspendedBits) = await Throttle.Backend.EnableDownloadSuppression(resolvedProfile).ConfigureAwait(false);
                }
                catch
                {
                    origCost = null;
                    suspendedBits = Array.Empty<string>();
                }
            }
            bool appliedMetered = !string.IsNullOrWhiteSpace(origCost);
            Throttle.Store.Save(BackgroundThrottleManager.FileName, new BgThrottleBackup(
                rules,
                true,
                appliedMetered ? resolvedProfile : null,
                origCost,
                appliedMetered,
                suspendedBits.Length > 0 ? suspendedBits : null));
            applied.Add($"Giới hạn nền ({rules.Length} app)");
        }
        else
        {
            Throttle.Store.Save<BgThrottleBackup?>(BackgroundThrottleManager.FileName, null);
            errors.Add("Giới hạn nền: " + (string.IsNullOrWhiteSpace(throttleErr) ? "Không tạo được giới hạn băng thông." : throttleErr));
        }
    }

    public async Task<string?> SetThrottlePaused(bool paused, OptimizerSettings settings, WifiAdapter? wifi)
    {
        await opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (paused == IsThrottlePaused) return null;
            if (paused)
            {
                if (Throttle.Current != null)
                    await Throttle.ClearSession().ConfigureAwait(false);
                IsThrottlePaused = true;
                return "Đã tạm tắt giới hạn tải nền.";
            }

            IsThrottlePaused = false;
            if (GameMode.Pending?.Active == true && settings.AutoBgThrottle)
            {
                var games = OptimizerSettings.ParseGameExecutables(settings.GameExecutable);
                string[] excluded = games.Concat(new[] { "gearup_booster.exe" }).ToArray();
                var targets = BackgroundThrottleManager.ParseApps(settings.ThrottleApps, settings.ThrottleMbps, excluded).ToArray();
                if (targets.Length > 0 || settings.BlockBackgroundDownloadsInSession)
                {
                    await Throttle.ApplyForSession(
                        targets,
                        excluded,
                        settings.BlockBackgroundDownloadsInSession).ConfigureAwait(false);
                    return "Đã bật lại giới hạn tải nền.";
                }
            }
            return null;
        }
        finally
        {
            opLock.Release();
        }
    }

    public async Task<string> DisableSession(Action<string>? progress = null)
    {
        await opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            IsThrottlePaused = false;
            var notes = new List<string>();
            if (GameMode.Pending != null)
            {
                progress?.Invoke("Đang khôi phục Wi-Fi Game Mode…");
                notes.Add(GameMode.Disable());
            }
            if (Throttle.Current != null)
            {
                progress?.Invoke("Đang gỡ giới hạn tải nền…");
                await Throttle.ClearSession().ConfigureAwait(false);
                notes.Add("Đã gỡ giới hạn tải nền");
            }
            return notes.Count == 0 ? "Tối ưu tạm thời đã tắt." : string.Join(" · ", notes);
        }
        finally
        {
            opLock.Release();
        }
    }

    public async Task<string> RestoreAllDefaults(Action<string>? progress = null)
    {
        await opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            IsThrottlePaused = false;
            var notes = new List<string>();
            if (GameMode.Pending != null)
            {
                progress?.Invoke("Đang khôi phục Wi-Fi Game Mode…");
                notes.Add(GameMode.Disable());
            }
            if (Throttle.Current != null)
            {
                progress?.Invoke("Đang gỡ giới hạn tải nền…");
                await Throttle.ClearSession().ConfigureAwait(false);
                notes.Add("Đã gỡ giới hạn nền");
            }
            if (Qos.Current != null || Qos.PendingNla != null)
            {
                progress?.Invoke("Đang gỡ ưu tiên DSCP / QoS…");
                await Qos.Remove().ConfigureAwait(false);
                notes.Add("Đã gỡ QoS DSCP");
            }
            if (NicTuner.Backup != null)
            {
                progress?.Invoke("Đang khôi phục Driver Wi-Fi về mặc định…");
                await NicTuner.Restore().ConfigureAwait(false);
                notes.Add("Đã khôi phục Driver gốc");
            }
            return notes.Count == 0 ? "Mọi thiết lập đã ở mặc định." : "ĐÃ KHÔI PHỤC GỐC: " + string.Join(" · ", notes);
        }
        finally
        {
            opLock.Release();
        }
    }

    public async Task<string?> RecoverCrashBackups()
    {
        await opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            IsThrottlePaused = false;
            var notes = new List<string>();
            if (GameMode.RecoverIfPending() is { } gm) notes.Add(gm);
            if (await Throttle.RecoverIfPending().ConfigureAwait(false) is { } th) notes.Add(th);
            if (await NicTuner.RecoverIfPending().ConfigureAwait(false) is { } nic) notes.Add(nic);
            return notes.Count == 0 ? null : string.Join(" · ", notes);
        }
        finally
        {
            opLock.Release();
        }
    }
}
