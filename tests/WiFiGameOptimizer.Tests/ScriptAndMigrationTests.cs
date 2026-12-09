using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WiFiGameOptimizer.Tests;

[TestClass]
public sealed class ScriptAndMigrationTests
{
    static string? FindRepoRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "WiFiGameOptimizer.csproj")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "src")))
                {
                    return dir.FullName;
                }
            }
        }
        return null;
    }

    [TestMethod]
    public void PowerShellScripts_ParseWithoutSyntaxErrors()
    {
        string? repoRoot = FindRepoRoot();
        Assert.IsNotNull(repoRoot, "Repository root must be discoverable.");

        string tempDir = TestPaths.CreateTempDir("psparse");
        try
        {
            var qosEntries = GameQos.BuildEntries("wwm.exe", new[] { "gearup_booster.exe" });
            var qosStmts = string.Join("; ", WindowsGameQosBackend.BuildCreatePolicyStatements(qosEntries, 46));
            var rules = BackgroundThrottleManager.BuildRules(
                BackgroundThrottleManager.ParseApps("chrome.exe, opera.exe", 3, new[] { "wwm.exe" }),
                new[] { "wwm.exe" });
            var thStmts = string.Join("; ", WindowsBgThrottleBackend.BuildCreateThrottleStatements(rules));
            string combinedPath = Path.Combine(tempDir, "combined-batch.ps1");
            File.WriteAllText(
                combinedPath,
                "$ErrorActionPreference='Continue'; " +
                $"try {{ {qosStmts}; Write-Output 'QOS_OK' }} catch {{ Write-Output ('QOS_ERR:' + $_.Exception.Message) }}; " +
                $"try {{ {thStmts}; Write-Output 'THROTTLE_OK' }} catch {{ Write-Output ('THROTTLE_ERR:' + $_.Exception.Message) }}",
                Encoding.UTF8);

            string[] files =
            {
                Path.Combine(repoRoot!, "Install-App.ps1"),
                Path.Combine(repoRoot!, "Uninstall-App.ps1"),
                Path.Combine(repoRoot!, "build.ps1"),
                Path.Combine(repoRoot!, "tests", "run-tests.ps1"),
                combinedPath
            };

            string psPath = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var parseErrors = new List<string>();
            foreach (string file in files)
            {
                Assert.IsTrue(File.Exists(file), $"Expected script file to exist: {file}");
                string escaped = file.Replace("'", "''");
                string cmd = $"$t=$null; $e=$null; [void][System.Management.Automation.Language.Parser]::ParseFile('{escaped}', [ref]$t, [ref]$e); if ($e.Count -gt 0) {{ $e | ForEach-Object {{ Write-Output $_.ToString() }}; exit 2 }}";
                var start = new ProcessStartInfo(psPath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                foreach (string arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", cmd })
                    start.ArgumentList.Add(arg);

                using var proc = Process.Start(start);
                Assert.IsNotNull(proc);
                string stdout = proc!.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                Assert.IsTrue(proc.WaitForExit(10000), $"PowerShell parser timed out on {file}");
                if (proc.ExitCode != 0)
                    parseErrors.Add($"{Path.GetFileName(file)}: {(string.IsNullOrWhiteSpace(stdout) ? stderr : stdout).Trim()}");
            }

            Assert.AreEqual(0, parseErrors.Count, "PowerShell parse errors found:\n" + string.Join("\n", parseErrors));
        }
        finally
        {
            TestPaths.DeleteDirSafe(tempDir);
        }
    }

    [TestMethod]
    public async Task V10FullSchemaSettingsAndBackups_MigrateAndRecoverCleanly()
    {
        string tempDir = TestPaths.CreateTempDir("v10full");
        try
        {
            string v10Settings = """
            {
              "AutoGameMode": false,
              "AutoDriver": true,
              "AutoDscp": false,
              "AutoBgThrottle": true,
              "GameExecutable": "valorant.exe",
              "DscpValue": 34,
              "ThrottleApps": "chrome.exe, steam.exe",
              "ThrottleMbps": 7,
              "MinimizeToTrayWhenActive": false,
              "AutoDscpGearUp": false,
              "EnableNotifications": false,
              "AutoOptimizeOnGearUp": false
            }
            """;
            File.WriteAllText(Path.Combine(tempDir, "settings.json"), v10Settings, Encoding.UTF8);

            var adapterId = Guid.NewGuid();
            File.WriteAllText(Path.Combine(tempDir, "nic-backup.json"), JsonSerializer.Serialize(new
            {
                AdapterId = adapterId,
                AdapterName = "Wi-Fi",
                OriginalValues = new Dictionary<string, string> { ["*PacketCoalescing"] = "1" },
                Verified = false
            }), Encoding.UTF8);

            File.WriteAllText(Path.Combine(tempDir, "qos-backup.json"), JsonSerializer.Serialize(new
            {
                PolicyName = "WFR_Game_wwmexe",
                Executable = "wwm.exe",
                DscpValue = 46,
                ModifiedNlaRegistry = true,
                OriginalNlaValue = (string?)null,
                Active = true,
                PolicyStore = "ActiveStore",
                ExtraPolicyNames = new[] { "WFR_Game_gearupboosterexe" }
            }), Encoding.UTF8);

            File.WriteAllText(Path.Combine(tempDir, "wifi-gamemode.json"), JsonSerializer.Serialize(new
            {
                AdapterId = adapterId,
                AdapterName = "Wi-Fi",
                OrigBackgroundScan = true,
                OrigMediaStreaming = false,
                PowerScheme = Guid.NewGuid(),
                OrigAcWifiPower = 2u,
                OrigDcWifiPower = 3u,
                AppliedBackgroundScan = true,
                AppliedMediaStreaming = true,
                AppliedPowerPlan = true,
                Active = true
            }), Encoding.UTF8);

            File.WriteAllText(Path.Combine(tempDir, "throttle-backup.json"), JsonSerializer.Serialize(new
            {
                Rules = new[] { new { PolicyName = "WFR_Limit_chromeexe", Executable = "chrome.exe", MbpsLimit = 3 } },
                Active = true
            }), Encoding.UTF8);

            var store = new StateStore(tempDir);
            var settings = store.LoadSettings();
            Assert.IsFalse(settings.AutoGameMode);
            Assert.AreEqual("valorant.exe", settings.GameExecutable);
            Assert.AreEqual(34, settings.DscpValue);
            Assert.AreEqual(NotificationMode.Off, settings.NotifyMode);
            Assert.IsFalse(settings.MinimizeToTrayAlways);
            Assert.IsTrue(settings.AutoOptimizeOnGame);
            Assert.AreEqual(45, settings.AutoOffDelaySeconds);

            var rt = new TestWifiRuntimeBackend(adapterId);
            var nic = new TestNicBackend(adapterId);
            var qos = new TestGameQosBackend { NlaValue = "1" };
            var bg = new TestBgThrottleBackend();
            var orch = new OptimizerOrchestrator(store, rt, nic, qos, bg);

            string? recovered = await orch.RecoverCrashBackups();
            Assert.IsNotNull(recovered);
            Assert.IsNull(orch.GameMode.Pending);
            Assert.IsNull(orch.Throttle.Current);
            Assert.IsNull(orch.NicTuner.Backup);
            Assert.AreEqual(1, nic.WriteCount);

            await orch.RestoreAllDefaults();
            Assert.IsNull(orch.Qos.Current);
            Assert.IsNull(qos.NlaValue);
        }
        finally
        {
            TestPaths.DeleteDirSafe(tempDir);
        }
    }
}
