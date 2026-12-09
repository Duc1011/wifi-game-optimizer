using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security;
using System.Text;

namespace WiFiGameOptimizer;

static class TaskbarIdentity
{
    public const string AppId = "WiFiGameOptimizer.App";

    static readonly Guid AppUserModelFmtId = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    static readonly PropertyKey KeyAppId = new(AppUserModelFmtId, 5);
    static readonly PropertyKey KeyRelaunchCommand = new(AppUserModelFmtId, 2);
    static readonly PropertyKey KeyRelaunchIcon = new(AppUserModelFmtId, 3);
    static readonly PropertyKey KeyRelaunchName = new(AppUserModelFmtId, 4);

    public static void SetProcessAppId()
    {
        try { SetCurrentProcessExplicitAppUserModelID(AppId); }
        catch { }
    }

    public static int ApplyWindowIdentity(IntPtr hwnd, string exePath)
    {
        if (hwnd == IntPtr.Zero) return -1;
        Guid iid = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
        int hr = SHGetPropertyStoreForWindow(hwnd, ref iid, out var store);
        if (hr != 0 || store == null) return hr;
        try
        {
            SetString(store, KeyAppId, AppId);
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                SetString(store, KeyRelaunchCommand, $"\"{exePath}\"");
                SetString(store, KeyRelaunchIcon, $"{exePath},0");
                SetString(store, KeyRelaunchName, "Wi-Fi Game Optimizer");
            }
            return store.Commit();
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    public static void SetOverlayIcon(IntPtr hwnd, Icon? icon, string description)
    {
        if (hwnd == IntPtr.Zero) return;
        ITaskbarList3? list = null;
        try
        {
            list = (ITaskbarList3)new CTaskbarList();
            if (list.HrInit() == 0)
                list.SetOverlayIcon(hwnd, icon?.Handle ?? IntPtr.Zero, description ?? string.Empty);
        }
        catch { }
        finally
        {
            if (list != null)
            {
                try { Marshal.ReleaseComObject(list); }
                catch { }
            }
        }
    }

    public static Icon CreateStatusDotIcon(Color dotColor)
    {
        using var bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var ring = new SolidBrush(Theme.Base);
            g.FillEllipse(ring, 1, 1, 14, 14);
            using var dot = new SolidBrush(dotColor);
            g.FillEllipse(dot, 3, 3, 10, 10);
        }
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally { DestroyIcon(hIcon); }
    }

    public static void CreateShortcut(string lnkPath, string targetExe, string description)
    {
        string? parent = Path.GetDirectoryName(lnkPath);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

        var link = (IShellLinkW)new CShellLink();
        try
        {
            link.SetPath(targetExe);
            string? workDir = Path.GetDirectoryName(targetExe);
            if (!string.IsNullOrEmpty(workDir)) link.SetWorkingDirectory(workDir);
            link.SetDescription(description);
            link.SetIconLocation(targetExe, 0);

            var props = (IPropertyStore)link;
            SetString(props, KeyAppId, AppId);
            int hr = props.Commit();
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);

            var persist = (IPersistFile)link;
            persist.Save(lnkPath, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    static void SetString(IPropertyStore store, PropertyKey key, string value)
    {
        var pv = new PropVariant { vt = 31 /* VT_LPWSTR */, ptr = Marshal.StringToCoTaskMemUni(value) };
        try
        {
            var k = key;
            int hr = store.SetValue(ref k, ref pv);
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        }
        finally { PropVariantClear(ref pv); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr ptr;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant pv);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046"), ClassInterface(ClassInterfaceType.None)]
    class CShellLink { }

    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList3
    {
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(IntPtr hwnd);
        [PreserveSig] int DeleteTab(IntPtr hwnd);
        [PreserveSig] int ActivateTab(IntPtr hwnd);
        [PreserveSig] int SetActiveAlt(IntPtr hwnd);
        [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
        [PreserveSig] int SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);
        [PreserveSig] int SetProgressState(IntPtr hwnd, int tbpFlags);
        [PreserveSig] int RegisterTab(IntPtr hwndTab, IntPtr hwndMDI);
        [PreserveSig] int UnregisterTab(IntPtr hwndTab);
        [PreserveSig] int SetTabOrder(IntPtr hwndTab, IntPtr hwndInsertBefore);
        [PreserveSig] int SetTabActive(IntPtr hwndTab, IntPtr hwndMDI, uint dwReserved);
        [PreserveSig] int ThumbBarAddButtons(IntPtr hwnd, uint cButtons, IntPtr pButtons);
        [PreserveSig] int ThumbBarUpdateButtons(IntPtr hwnd, uint cButtons, IntPtr pButtons);
        [PreserveSig] int ThumbBarSetImageList(IntPtr hwnd, IntPtr himl);
        [PreserveSig] int SetOverlayIcon(IntPtr hwnd, IntPtr hIcon, [MarshalAs(UnmanagedType.LPWStr)] string pszDescription);
        [PreserveSig] int SetThumbnailTooltip(IntPtr hwnd, [MarshalAs(UnmanagedType.LPWStr)] string pszTip);
        [PreserveSig] int SetThumbnailClip(IntPtr hwnd, IntPtr prcClip);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    class CTaskbarList { }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

    [DllImport("shell32.dll")]
    static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore propertyStore);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PropVariant pvar);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyIcon(IntPtr hIcon);
}

static class StartupTaskHelper
{
    public const string TaskName = "WiFiGameOptimizer_Autostart";

    public static bool IsStartupTaskEnabled()
    {
        try
        {
            var (exit, _) = RunSchtasks($"/Query /TN {TaskName}");
            return exit == 0;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string? Error) SetStartupTask(bool enabled, string exePath)
    {
        if (!enabled)
        {
            try
            {
                var (exit, output) = RunSchtasks($"/Delete /TN {TaskName} /F");
                if (exit == 0 || !IsStartupTaskEnabled())
                    return (true, null);
                return (false, string.IsNullOrWhiteSpace(output)
                    ? "Không xóa được tác vụ khởi động cùng Windows (cần quyền Quản trị)."
                    : output);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        if (string.IsNullOrWhiteSpace(exePath))
            return (false, "Không xác định được đường dẫn tệp thực thi.");

        string tempXml = Path.Combine(Path.GetTempPath(), $"wgo-task-{Guid.NewGuid():N}.xml");
        try
        {
            string xml = BuildTaskXml(exePath);
            File.WriteAllText(tempXml, xml, Encoding.Unicode);
            var (exit, output) = RunSchtasks($"/Create /TN {TaskName} /XML \"{tempXml}\" /F");
            if (exit == 0)
                return (true, null);
            return (false, string.IsNullOrWhiteSpace(output)
                ? "Không đăng ký được tác vụ khởi động cùng Windows (hãy chạy ứng dụng với quyền Admin)."
                : output);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            try
            {
                if (File.Exists(tempXml))
                    File.Delete(tempXml);
            }
            catch { }
        }
    }

    internal static string BuildTaskXml(string exePath)
    {
        string escapedExe = SecurityElement.Escape(exePath) ?? exePath;
        string workDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        string escapedWorkDir = SecurityElement.Escape(workDir) ?? string.Empty;
        string workDirTag = string.IsNullOrWhiteSpace(escapedWorkDir)
            ? string.Empty
            : $"\r\n      <WorkingDirectory>{escapedWorkDir}</WorkingDirectory>";

        return
            "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
            "  <Triggers>\r\n" +
            "    <LogonTrigger>\r\n" +
            "      <Enabled>true</Enabled>\r\n" +
            "    </LogonTrigger>\r\n" +
            "  </Triggers>\r\n" +
            "  <Principals>\r\n" +
            "    <Principal id=\"Author\">\r\n" +
            "      <LogonType>InteractiveToken</LogonType>\r\n" +
            "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
            "    </Principal>\r\n" +
            "  </Principals>\r\n" +
            "  <Settings>\r\n" +
            "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
            "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
            "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
            "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
            "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
            "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
            "    <Enabled>true</Enabled>\r\n" +
            "    <Hidden>false</Hidden>\r\n" +
            "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
            "    <Priority>7</Priority>\r\n" +
            "  </Settings>\r\n" +
            "  <Actions Context=\"Author\">\r\n" +
            "    <Exec>\r\n" +
            $"      <Command>{escapedExe}</Command>\r\n" +
            "      <Arguments>--tray</Arguments>" +
            workDirTag + "\r\n" +
            "    </Exec>\r\n" +
            "  </Actions>\r\n" +
            "</Task>\r\n";
    }

    static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        var start = new ProcessStartInfo("schtasks.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        using var proc = Process.Start(start);
        if (proc == null) return (-1, "Không khởi chạy được schtasks.exe.");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(5000);
        string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        return (proc.HasExited ? proc.ExitCode : -1, combined.Trim());
    }
}
