using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WiFiGameOptimizer;

static class Program
{
    internal const string AppVersion = "v1.1";
    const string WakeEventName = @"Local\WiFiGameOptimizer_Wake";
    const string ExitEventName = @"Local\WiFiGameOptimizer_Exit";
    const string AppMutexName = @"Local\WiFiGameOptimizer_Mutex";
    const string UiCheckMutexName = @"Local\WiFiGameOptimizerUiCheck";
    const long ErrorLogMaxBytes = 256 * 1024;

    internal static bool StartInTrayRequested { get; private set; }
    internal static Action? RequestGracefulExitAction { get; set; }

    [STAThread]
    static int Main(string[] args)
    {
        TaskbarIdentity.SetProcessAppId();
        var root = Environment.GetEnvironmentVariable("WIFI_OPTIMIZER_DATA") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WiFiGameOptimizer");

        if (args.Any(a => string.Equals(a, "--check", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(a, "--check-live", StringComparison.OrdinalIgnoreCase)))
        {
            bool live = args.Any(a => string.Equals(a, "--check-live", StringComparison.OrdinalIgnoreCase));
            return Verification.Run(live, root).GetAwaiter().GetResult();
        }
        if (args.Length >= 3 && string.Equals(args[0], "--create-shortcut", StringComparison.OrdinalIgnoreCase))
        {
            TaskbarIdentity.CreateShortcut(args[1], args[2], "Tối ưu Wi-Fi cho game 1 chạm");
            return 0;
        }
        if (args.Any(a => string.Equals(a, "--exit-graceful", StringComparison.OrdinalIgnoreCase)))
            return SignalGracefulExit();

        bool uiCheck = args.Any(a => string.Equals(a, "--ui-check", StringComparison.OrdinalIgnoreCase));
        bool startInTray = !uiCheck && args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
        bool relaunch = !uiCheck && args.Any(a => string.Equals(a, "--relaunch", StringComparison.OrdinalIgnoreCase));
        StartInTrayRequested = startInTray;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using var mutex = new Mutex(false, uiCheck ? UiCheckMutexName : AppMutexName);
        bool held;
        try { held = mutex.WaitOne(relaunch ? 5000 : 0); }
        catch (AbandonedMutexException) { held = true; }
        if (!held)
        {
            if (!startInTray)
            {
                try
                {
                    using var wake = EventWaitHandle.OpenExisting(WakeEventName);
                    wake.Set();
                }
                catch { }
            }
            return 0;
        }

        EventWaitHandle? wakeSignal = null;
        EventWaitHandle? exitSignal = null;
        using var stopSignals = new CancellationTokenSource();
        Task? signalTask = null;
        try
        {
            using var form = new MainForm(new StateStore(root), uiCheck);
            if (!uiCheck)
            {
                wakeSignal = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
                exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
                var handles = new WaitHandle[] { wakeSignal, exitSignal, stopSignals.Token.WaitHandle };
                signalTask = Task.Run(() =>
                {
                    while (!stopSignals.IsCancellationRequested)
                    {
                        int signaled = WaitHandle.WaitAny(handles);
                        if (signaled == 0)
                        {
                            try { form.ShowFromTray(); } catch { }
                        }
                        else if (signaled == 1)
                        {
                            try { RequestGracefulExitAction?.Invoke(); } catch { }
                        }
                        else
                        {
                            break;
                        }
                    }
                });
            }
            Application.Run(form);
            return form.SmokeExitCode;
        }
        catch (Exception e)
        {
            AppendErrorLog(root, e);
            if (!uiCheck) MessageBox.Show(e.Message, "Wi-Fi Game Optimizer");
            return 1;
        }
        finally
        {
            stopSignals.Cancel();
            try { signalTask?.Wait(300); } catch { }
            wakeSignal?.Dispose();
            exitSignal?.Dispose();
            try { mutex.ReleaseMutex(); } catch { }
        }
    }

    static int SignalGracefulExit()
    {
        try
        {
            using var exit = EventWaitHandle.OpenExisting(ExitEventName);
            exit.Set();
        }
        catch { }

        try
        {
            using var mutex = new Mutex(false, AppMutexName);
            bool acquired = false;
            try { acquired = mutex.WaitOne(4000); }
            catch (AbandonedMutexException) { acquired = true; }
            finally
            {
                if (acquired)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }
        catch { }
        return 0;
    }

    internal static void AppendErrorLog(string root, Exception e)
    {
        try
        {
            Directory.CreateDirectory(root);
            string logPath = Path.Combine(root, "error.log");
            if (File.Exists(logPath) && new FileInfo(logPath).Length > ErrorLogMaxBytes)
            {
                string rotatedPath = Path.Combine(root, "error.log.1");
                File.Move(logPath, rotatedPath, overwrite: true);
            }
            File.AppendAllText(logPath, $"[{DateTimeOffset.Now:O}] {e}{Environment.NewLine}");
        }
        catch { }
    }
}
