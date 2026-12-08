using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace WiFiGameOptimizer;

record OptimizationResult(bool HasErrors, string Summary);

sealed class OptimizerOrchestrator
{
    public WifiGameMode GameMode { get; }
    public WifiAdapterTuner NicTuner { get; }
    public GameQos Qos { get; }
    public BackgroundThrottleManager Throttle { get; }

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

    public async Task<OptimizationResult> EnableAll(WifiAdapter wifi, OptimizerSettings settings, Action<string>? progress = null)
    {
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
            try
            {
                var recs = WifiAdapterTuner.Recommend(NicTuner.Read(wifi.Id));
                int needCount = recs.Count(r => !r.AlreadyOptimal);
                if (needCount > 0)
                {
                    progress?.Invoke($"Đang tối ưu {needCount} thông số Driver Wi-Fi (card sẽ khởi động lại nhanh)…");
                    int changed = await NicTuner.Apply(wifi, recs);
                    applied.Add($"Driver ({changed} mục)");
                    // Re-apply WLAN Game Mode handle if adapter restarted during driver apply.
                    if (settings.AutoGameMode)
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

        if (settings.AutoDscp && !string.IsNullOrWhiteSpace(settings.GameExecutable))
        {
            try
            {
                string[] extra = settings.AutoDscpGearUp ? new[] { "gearup_booster.exe" } : Array.Empty<string>();
                string targetLabel = settings.AutoDscpGearUp ? $"{settings.GameExecutable} + GearUP" : settings.GameExecutable;
                progress?.Invoke($"Đang bật ưu tiên DSCP {settings.DscpValue} cho {targetLabel}…");
                await Qos.Apply(settings.GameExecutable, settings.DscpValue, extra);
                applied.Add($"DSCP {settings.DscpValue} ({targetLabel})");
            }
            catch (Exception ex) { errors.Add("DSCP: " + ex.Message); }
        }

        if (settings.AutoBgThrottle)
        {
            try
            {
                var targets = BackgroundThrottleManager.ParseApps(settings.ThrottleApps, settings.ThrottleMbps).ToArray();
                if (targets.Length > 0)
                {
                    progress?.Invoke($"Đang giới hạn {targets.Length} ứng dụng nền ({settings.ThrottleMbps} Mb/s)…");
                    int n = await Throttle.ApplyForSession(targets);
                    applied.Add($"Giới hạn nền ({n} app)");
                }
            }
            catch (Exception ex) { errors.Add("Giới hạn nền: " + ex.Message); }
        }

        if (applied.Count == 0 && errors.Count == 0)
            return new(false, "Chưa chọn mục tối ưu nào.");
        if (errors.Count == 0)
            return new(false, "ĐÃ BẬT TỐI ƯU: " + string.Join(" · ", applied));
        if (applied.Count > 0)
            return new(true, "Đã bật một phần (" + string.Join(" · ", applied) + ") · Lỗi: " + string.Join("; ", errors));
        return new(true, "Lỗi: " + string.Join("; ", errors));
    }

    public async Task<string> DisableSession(Action<string>? progress = null)
    {
        var notes = new List<string>();
        if (GameMode.Pending != null)
        {
            progress?.Invoke("Đang khôi phục Wi-Fi Game Mode…");
            notes.Add(GameMode.Disable());
        }
        if (Throttle.Current != null)
        {
            progress?.Invoke("Đang gỡ giới hạn tải nền…");
            await Throttle.ClearSession();
            notes.Add("Đã gỡ giới hạn tải nền");
        }
        return notes.Count == 0 ? "Tối ưu tạm thời đã tắt." : string.Join(" · ", notes);
    }

    public async Task<string> RestoreAllDefaults(Action<string>? progress = null)
    {
        var notes = new List<string>();
        if (GameMode.Pending != null)
        {
            progress?.Invoke("Đang khôi phục Wi-Fi Game Mode…");
            notes.Add(GameMode.Disable());
        }
        if (Throttle.Current != null)
        {
            progress?.Invoke("Đang gỡ giới hạn tải nền…");
            await Throttle.ClearSession();
            notes.Add("Đã gỡ giới hạn nền");
        }
        if (Qos.Current != null)
        {
            progress?.Invoke("Đang gỡ ưu tiên DSCP / QoS…");
            await Qos.Remove();
            notes.Add("Đã gỡ QoS DSCP");
        }
        if (NicTuner.Backup != null)
        {
            progress?.Invoke("Đang khôi phục Driver Wi-Fi về mặc định…");
            await NicTuner.Restore();
            notes.Add("Đã khôi phục Driver gốc");
        }
        return notes.Count == 0 ? "Mọi thiết lập đã ở mặc định." : "ĐÃ KHÔI PHỤC GỐC: " + string.Join(" · ", notes);
    }

    public async Task<string?> RecoverCrashBackups()
    {
        var notes = new List<string>();
        if (GameMode.RecoverIfPending() is { } gm) notes.Add(gm);
        if (await Throttle.RecoverIfPending() is { } th) notes.Add(th);
        return notes.Count == 0 ? null : string.Join(" · ", notes);
    }
}
