using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: AssemblyTitle("Wi-Fi Game Optimizer")]
[assembly: AssemblyProduct("Wi-Fi Game Optimizer")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyInformationalVersion("1.1.0")]

static class Launcher
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

    [STAThread]
    static int Main(string[] args)
    {
        try { SetCurrentProcessExplicitAppUserModelID("WiFiGameOptimizer.App"); } catch { }
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WiFiGameOptimizer.dll");
        try
        {
            string host = Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ??
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
            string flag = args.Length >= 1 ? " " + string.Join(" ", Array.ConvertAll(args, a => "\"" + a + "\"")) : "";
            var start = new ProcessStartInfo(host, "\"" + path + "\"" + flag)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            start.EnvironmentVariables["WIFI_OPTIMIZER_EXE"] = Application.ExecutablePath;

            bool isCli = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--check", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--check-live", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--ui-check", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--create-shortcut", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--exit-graceful", StringComparison.OrdinalIgnoreCase))
                {
                    isCli = true;
                    break;
                }
            }

            using (var process = Process.Start(start))
            {
                if (process == null) throw new InvalidOperationException("Could not start Wi-Fi Game Optimizer.");
                if (!isCli)
                {
                    process.WaitForExit(500);
                    if (process.HasExited && process.ExitCode != 0)
                    {
                        MessageBox.Show("Wi-Fi Game Optimizer exited with code " + process.ExitCode +
                            ". See %LOCALAPPDATA%\\WiFiGameOptimizer\\error.log if present.", "Wi-Fi Game Optimizer");
                        return process.ExitCode;
                    }
                    return 0;
                }

                process.WaitForExit();
                return process.ExitCode;
            }
        }
        catch (Exception error) { MessageBox.Show(error.Message, "Wi-Fi Game Optimizer"); return 1; }
    }
}
