using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace WiFiGameOptimizer;

record OptimizerSettings(
    bool AutoGameMode = true,
    bool AutoDriver = true,
    bool AutoDscp = true,
    bool AutoBgThrottle = true,
    string GameExecutable = "wwm.exe",
    int DscpValue = 46,
    string ThrottleApps = "opera.exe, chrome.exe, msedge.exe, OneDrive.exe, wpscloudsvr.exe, steam.exe, Zalo.exe",
    int ThrottleMbps = 3,
    bool MinimizeToTrayWhenActive = true,
    bool AutoDscpGearUp = true,
    bool EnableNotifications = true,
    bool AutoOptimizeOnGearUp = true);

sealed class StateStore
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General) { WriteIndented = true };
    readonly object sync = new();
    public string Root { get; }

    public StateStore(string? customRoot = null)
    {
        string defaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WiFiGameOptimizer");
        Root = string.IsNullOrWhiteSpace(customRoot) ? defaultRoot : customRoot;
        Directory.CreateDirectory(Root);

        if (string.Equals(Path.GetFullPath(Root).TrimEnd('\\'), Path.GetFullPath(defaultRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            MigrateLegacyBackups();
    }

    void MigrateLegacyBackups()
    {
        string legacyDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WiFiFlightRecorder");
        if (!Directory.Exists(legacyDir)) return;
        foreach (string name in new[] { "nic-backup.json", "qos-backup.json" })
        {
            string dst = Path.Combine(Root, name);
            string src = Path.Combine(legacyDir, name);
            if (!File.Exists(dst) && File.Exists(src))
            {
                try { File.Copy(src, dst, overwrite: false); }
                catch { }
            }
        }
    }

    public T? Load<T>(string file)
    {
        lock (sync)
        {
            var path = Path.Combine(Root, file);
            if (!File.Exists(path)) return default;
            try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), Json); }
            catch (JsonException) { return default; }
        }
    }

    public void Save<T>(string file, T value)
    {
        lock (sync)
        {
            var path = Path.Combine(Root, file);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(value, Json), Encoding.UTF8);
            File.Move(temp, path, true);
        }
    }

    public OptimizerSettings LoadSettings() => Load<OptimizerSettings>("settings.json") ?? new OptimizerSettings();
    public void SaveSettings(OptimizerSettings settings) => Save("settings.json", settings);
}
