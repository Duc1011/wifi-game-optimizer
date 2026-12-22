using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace WiFiGameOptimizer;

enum NotificationMode
{
    All = 0,
    ErrorsOnly = 1,
    Off = 2
}

sealed record OptimizerSettings
{
    public bool AutoGameMode { get; init; } = true;
    public bool AutoDriver { get; init; } = true;
    public bool AutoDscp { get; init; } = true;
    public bool AutoBgThrottle { get; init; } = true;
    public string GameExecutable { get; init; } = "";
    public int DscpValue { get; init; } = 46;
    public string ThrottleApps { get; init; } = "OneDrive.exe, steam.exe, EpicGamesLauncher.exe, chrome.exe, msedge.exe, opera.exe, qbittorrent.exe";
    public int ThrottleMbps { get; init; } = 3;
    public bool MinimizeToTrayWhenActive { get; init; } = true;
    public bool AutoDscpGearUp { get; init; } = true;
    public bool EnableNotifications { get; init; } = true;
    public bool AutoOptimizeOnGearUp { get; init; } = true;

    // v1.1 settings
    public NotificationMode NotifyMode { get; init; } = NotificationMode.All;
    public bool SoundAlertInFullscreen { get; init; } = true;
    public bool AutoOptimizeOnGame { get; init; } = true;
    public bool AutoOffWhenIdle { get; init; } = true;
    public int AutoOffDelaySeconds { get; init; } = 45;
    public bool BlockBackgroundDownloadsInSession { get; init; } = true;
    public bool MinimizeToTrayAlways { get; init; } = true;
    public bool StartWithWindows { get; init; } = false;

    public static string[] ParseGameExecutables(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        var tokens = raw.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(tokens.Length);
        foreach (string token in tokens)
        {
            string trimmed = token.Trim();
            if (trimmed.Length == 0) continue;
            if (seen.Add(trimmed))
                result.Add(trimmed);
        }
        return result.ToArray();
    }
}

sealed class StateStore
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General) { WriteIndented = true };
    readonly object sync = new();
    readonly Dictionary<(string File, Type TargetType), object?> cache = new(CacheKeyComparer.Instance);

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
            var key = (file, typeof(T));
            if (cache.TryGetValue(key, out var cached))
                return cached is null ? default : cached is T hit ? hit : default;

            var path = Path.Combine(Root, file);
            if (!File.Exists(path))
            {
                cache[key] = null;
                return default;
            }
            try
            {
                var loaded = JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), Json);
                cache[key] = loaded;
                return loaded;
            }
            catch (JsonException)
            {
                return default;
            }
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

            InvalidateFileLocked(file);
            cache[(file, typeof(T))] = value;
        }
    }

    public OptimizerSettings LoadSettings()
    {
        lock (sync)
        {
            const string file = "settings.json";
            var key = (file, typeof(OptimizerSettings));
            if (cache.TryGetValue(key, out var cached))
                return cached is OptimizerSettings hit ? hit : new OptimizerSettings();

            var path = Path.Combine(Root, file);
            if (!File.Exists(path))
            {
                var defaults = new OptimizerSettings();
                cache[key] = defaults;
                return defaults;
            }

            string raw;
            try { raw = File.ReadAllText(path, Encoding.UTF8); }
            catch (IOException) { return new OptimizerSettings(); }

            OptimizerSettings? loaded;
            bool hasNotifyMode = false;
            bool hasMinimizeAlways = false;
            try
            {
                using (var doc = JsonDocument.Parse(raw))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        hasNotifyMode = HasPropertyIgnoreCase(doc.RootElement, nameof(OptimizerSettings.NotifyMode));
                        hasMinimizeAlways = HasPropertyIgnoreCase(doc.RootElement, nameof(OptimizerSettings.MinimizeToTrayAlways));
                    }
                }
                loaded = JsonSerializer.Deserialize<OptimizerSettings>(raw, Json);
            }
            catch (JsonException)
            {
                return new OptimizerSettings();
            }

            if (loaded == null)
            {
                var defaults = new OptimizerSettings();
                cache[key] = defaults;
                return defaults;
            }

            var migrated = loaded;
            if (!hasNotifyMode && !migrated.EnableNotifications)
                migrated = migrated with { NotifyMode = NotificationMode.Off };
            if (!hasMinimizeAlways && !migrated.MinimizeToTrayWhenActive)
                migrated = migrated with { MinimizeToTrayAlways = false };

            int clampedDelay = Math.Clamp(migrated.AutoOffDelaySeconds, 15, 300);
            if (clampedDelay != migrated.AutoOffDelaySeconds)
                migrated = migrated with { AutoOffDelaySeconds = clampedDelay };

            cache[key] = migrated;
            return migrated;
        }
    }

    public void SaveSettings(OptimizerSettings settings)
    {
        var normalized = settings with
        {
            EnableNotifications = settings.NotifyMode != NotificationMode.Off,
            AutoOffDelaySeconds = Math.Clamp(settings.AutoOffDelaySeconds, 15, 300)
        };
        Save("settings.json", normalized);
    }

    void InvalidateFileLocked(string file)
    {
        List<(string File, Type TargetType)>? toRemove = null;
        foreach (var k in cache.Keys)
        {
            if (string.Equals(k.File, file, StringComparison.OrdinalIgnoreCase))
                (toRemove ??= new()).Add(k);
        }
        if (toRemove != null)
        {
            foreach (var k in toRemove)
                cache.Remove(k);
        }
    }

    static bool HasPropertyIgnoreCase(JsonElement obj, string name)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    sealed class CacheKeyComparer : IEqualityComparer<(string File, Type TargetType)>
    {
        public static readonly CacheKeyComparer Instance = new();

        public bool Equals((string File, Type TargetType) x, (string File, Type TargetType) y) =>
            x.TargetType == y.TargetType && string.Equals(x.File, y.File, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string File, Type TargetType) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.File ?? string.Empty), obj.TargetType);
    }
}
