using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

    [DllImport("shell32.dll")]
    static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore propertyStore);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PropVariant pvar);
}
