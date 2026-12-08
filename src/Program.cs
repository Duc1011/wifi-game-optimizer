using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WiFiGameOptimizer;

static class Program
{
    const string WakeEventName = @"Local\WiFiGameOptimizer_Wake";

    [STAThread]
    static int Main(string[] args)
    {
        TaskbarIdentity.SetProcessAppId();
        var root = Environment.GetEnvironmentVariable("WIFI_OPTIMIZER_DATA") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WiFiGameOptimizer");
        if (args.Contains("--check") || args.Contains("--check-live"))
            return Verification.Run(args.Contains("--check-live"), root).GetAwaiter().GetResult();
        if (args.Length >= 3 && args[0] == "--create-shortcut")
        {
            TaskbarIdentity.CreateShortcut(args[1], args[2], "Tối ưu Wi-Fi cho game 1 chạm");
            return 0;
        }

        bool uiCheck = args.Contains("--ui-check");
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using var mutex = new Mutex(false, uiCheck ? @"Local\WiFiGameOptimizerUiCheck" : @"Local\WiFiGameOptimizer_Mutex");
        bool held;
        try { held = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { held = true; }
        if (!held)
        {
            try
            {
                using var wake = EventWaitHandle.OpenExisting(WakeEventName);
                wake.Set();
            }
            catch { }
            return 0;
        }

        EventWaitHandle? wakeSignal = null;
        using var stopWake = new CancellationTokenSource();
        try
        {
            using var form = new MainForm(new StateStore(root), uiCheck);
            if (!uiCheck)
            {
                wakeSignal = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
                var handles = new WaitHandle[] { wakeSignal, stopWake.Token.WaitHandle };
                _ = Task.Run(() =>
                {
                    while (!stopWake.IsCancellationRequested)
                    {
                        if (WaitHandle.WaitAny(handles) == 0)
                            form.ShowFromTray();
                        else
                            break;
                    }
                });
            }
            Application.Run(form);
            return form.SmokeExitCode;
        }
        catch (Exception e)
        {
            Directory.CreateDirectory(root);
            File.AppendAllText(Path.Combine(root, "error.log"), $"[{DateTimeOffset.Now:O}] {e}{Environment.NewLine}");
            if (!uiCheck) MessageBox.Show(e.Message, "Wi-Fi Game Optimizer");
            return 1;
        }
        finally
        {
            stopWake.Cancel();
            wakeSignal?.Dispose();
            mutex.ReleaseMutex();
        }
    }
}
