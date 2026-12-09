using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WiFiGameOptimizer.Tests;

[TestClass]
public sealed class AntiPlaceboAndIntegrityTests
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
    public void SourceCode_ContainsZeroPlaceboTweaks()
    {
        string? repoRoot = FindRepoRoot();
        Assert.IsNotNull(repoRoot, "Repository root with src/ must be discoverable.");

        string srcDir = Path.Combine(repoRoot!, "src");
        string[] forbidden =
        {
            "Tcp" + "AckFrequency",
            "TCP" + "NoDelay",
            "Network" + "ThrottlingIndex",
            "System" + "Responsiveness",
            "Set-Dns" + "ClientServerAddress",
            "netsh int" + "erface ip set dns",
            "netsh int" + " tcp",
            ".json" + "l"
        };

        foreach (string file in Directory.GetFiles(srcDir, "*.cs"))
        {
            string name = Path.GetFileName(file);
            if (name.Equals("Verification.cs", StringComparison.OrdinalIgnoreCase))
                continue;
            string content = File.ReadAllText(file, Encoding.UTF8);
            foreach (string token in forbidden)
            {
                Assert.IsFalse(content.Contains(token, StringComparison.OrdinalIgnoreCase),
                    $"Forbidden anti-placebo/telemetry token '{token}' found in src/{name}.");
            }
        }
    }

    [TestMethod]
    public void VersionIdentifiers_AreConsistentAtV11()
    {
        Assert.AreEqual("v1.1", Program.AppVersion);

        string? repoRoot = FindRepoRoot();
        Assert.IsNotNull(repoRoot);

        string csproj = File.ReadAllText(Path.Combine(repoRoot!, "WiFiGameOptimizer.csproj"), Encoding.UTF8);
        StringAssert.Contains(csproj, "<TargetFramework>net8.0-windows</TargetFramework>");
        StringAssert.Contains(csproj, "<Version>1.1.0</Version>");

        string asmInfo = File.ReadAllText(Path.Combine(repoRoot!, "src", "AssemblyInfo.cs"), Encoding.UTF8);
        StringAssert.Contains(asmInfo, "1.1.0.0");

        string manifest = File.ReadAllText(Path.Combine(repoRoot!, "assets", "app.manifest"), Encoding.UTF8);
        StringAssert.Contains(manifest, "version=\"1.1.0.0\"");

        string launcher = File.ReadAllText(Path.Combine(repoRoot!, "tools", "Launcher.cs"), Encoding.UTF8);
        StringAssert.Contains(launcher, "1.1.0.0");
    }

    [TestMethod]
    public void StateStore_ProducesZeroJsonlTelemetryFiles()
    {
        string tempDir = TestPaths.CreateTempDir("nojsonl");
        try
        {
            var store = new StateStore(tempDir);
            store.SaveSettings(new OptimizerSettings());
            store.Save("wifi-gamemode.json", new WifiGameModeBackup(Guid.NewGuid(), "Wi-Fi", true, false, null, 2, 2, true, true, false, true));
            Assert.AreEqual(0, Directory.GetFiles(tempDir, "*.jsonl", SearchOption.AllDirectories).Length);
        }
        finally
        {
            TestPaths.DeleteDirSafe(tempDir);
        }
    }
}
