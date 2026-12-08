using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace WiFiGameOptimizer;

enum GearUpState { NotRunning, Idle, Boosting, ConnectionError }

record GearUpProbeSnapshot(
    bool ProcessRunning,
    bool DriverRunning,
    bool GameRunning,
    bool WifiConnected,
    bool GatewayReachable,
    int RelayTcpEstablished,
    int LocalProxyEstablished,
    int PendingSynCount,
    int UdpRelayEndpoints);

record GearUpStatus(
    GearUpState State,
    string ShortText,
    string Detail,
    int RelayCount,
    bool WifiOk,
    bool StateChanged);

interface IGearUpProbe
{
    GearUpProbeSnapshot Probe(string gameExecutable);
}

sealed class GearUpMonitor
{
    readonly IGearUpProbe probe;
    GearUpState lastState = GearUpState.NotRunning;
    string lastShort = "Chưa mở";
    string lastDetail = "";
    bool wasBoosting;
    int consecutiveDisconnectTicks;
    int consecutiveWifiFailTicks;

    public GearUpMonitor(IGearUpProbe probe) => this.probe = probe;

    public GearUpStatus LastStatus => new(lastState, lastShort, lastDetail, 0, true, false);

    public GearUpStatus Poll(string gameExecutable) => Evaluate(probe.Probe(gameExecutable));

    public GearUpStatus Evaluate(GearUpProbeSnapshot snap)
    {
        bool wifiOk = snap.WifiConnected && snap.GatewayReachable;
        consecutiveWifiFailTicks = wifiOk ? 0 : consecutiveWifiFailTicks + 1;

        bool hasActiveBoost = snap.ProcessRunning && snap.DriverRunning &&
            (snap.LocalProxyEstablished >= 1 || (snap.RelayTcpEstablished >= 3 && snap.UdpRelayEndpoints >= 4));

        GearUpState nextState;
        string shortText;
        string detail;

        if (!snap.ProcessRunning)
        {
            if (wasBoosting && snap.GameRunning)
            {
                nextState = GearUpState.ConnectionError;
                shortText = "Bị tắt đột ngột!";
                detail = "GearUP vừa bị đóng đột ngột khi game đang chạy!";
            }
            else
            {
                wasBoosting = false;
                consecutiveDisconnectTicks = 0;
                nextState = GearUpState.NotRunning;
                shortText = "Chưa mở";
                detail = "GearUP Booster chưa được mở.";
            }
        }
        else if (!snap.DriverRunning && (wasBoosting || snap.LocalProxyEstablished >= 1 || snap.PendingSynCount >= 2))
        {
            consecutiveDisconnectTicks = 0;
            nextState = GearUpState.ConnectionError;
            shortText = "Lỗi driver gunetfilter!";
            detail = "Driver mạng GearUP (gunetfilter) chưa chạy — Boost có thể không hoạt động!";
        }
        else if (!wifiOk && (wasBoosting || snap.GameRunning || hasActiveBoost))
        {
            if (!snap.WifiConnected || consecutiveWifiFailTicks >= 2)
            {
                nextState = GearUpState.ConnectionError;
                shortText = "Mất kết nối Wi-Fi!";
                detail = "Mất kết nối Wi-Fi / Router — GearUP đang bị gián đoạn!";
            }
            else
            {
                // Hold previous state for 1 tick to ignore single-packet ICMP jitter.
                nextState = lastState;
                shortText = lastShort;
                detail = lastDetail;
            }
        }
        else if (hasActiveBoost && wifiOk)
        {
            wasBoosting = true;
            consecutiveDisconnectTicks = 0;
            nextState = GearUpState.Boosting;
            shortText = snap.RelayTcpEstablished >= 2
                ? $"Đang Boost ổn định ({snap.RelayTcpEstablished} relay)"
                : "Đang Boost ổn định";
            detail = $"GearUP hoạt động bình thường ({snap.RelayTcpEstablished} TCP relay · {snap.UdpRelayEndpoints} cổng UDP).";
        }
        else
        {
            if (wasBoosting && (snap.GameRunning || snap.PendingSynCount >= 1))
            {
                consecutiveDisconnectTicks++;
                if (consecutiveDisconnectTicks >= 2)
                {
                    nextState = GearUpState.ConnectionError;
                    shortText = "Mất kết nối Boost!";
                    detail = "GearUP mất kết nối máy chủ Boost (rớt relay hoặc đang kết nối lại)!";
                }
                else
                {
                    // Debounce brief route handoff for 1 tick.
                    nextState = lastState == GearUpState.Boosting ? GearUpState.Boosting : GearUpState.Idle;
                    shortText = nextState == GearUpState.Boosting ? lastShort : "Đã mở · Chưa Boost";
                    detail = nextState == GearUpState.Boosting ? lastDetail : "Đang kiểm tra lại đường truyền GearUP…";
                }
            }
            else if (!wasBoosting && snap.PendingSynCount >= 2)
            {
                consecutiveDisconnectTicks++;
                if (consecutiveDisconnectTicks >= 2)
                {
                    nextState = GearUpState.ConnectionError;
                    shortText = "Lỗi kết nối máy chủ!";
                    detail = "GearUP không kết nối được máy chủ Boost!";
                }
                else
                {
                    nextState = GearUpState.Idle;
                    shortText = "Đã mở · Chưa Boost";
                    detail = "GearUP đang kết nối tới máy chủ Boost…";
                }
            }
            else
            {
                wasBoosting = false;
                consecutiveDisconnectTicks = 0;
                nextState = GearUpState.Idle;
                shortText = "Đã mở · Chưa Boost";
                detail = "GearUP đang mở và sẵn sàng, chưa bật Boost game.";
            }
        }

        bool changed = nextState != lastState ||
            (nextState == GearUpState.ConnectionError && !string.Equals(detail, lastDetail, StringComparison.Ordinal));
        lastState = nextState;
        lastShort = shortText;
        lastDetail = detail;

        return new(nextState, shortText, detail, snap.RelayTcpEstablished, wifiOk, changed);
    }
}

sealed class WindowsGearUpProbe : IGearUpProbe
{
    const int AfInet = 2;
    const int TcpTableOwnerPidAll = 5;
    const int UdpTableOwnerPid = 1;
    const int TcpStateSynSent = 3;
    const int TcpStateEstablished = 5;
    const uint ScManagerConnect = 0x0001;
    const uint ServiceQueryStatus = 0x0004;
    const uint ServiceRunning = 4;

    public GearUpProbeSnapshot Probe(string gameExecutable)
    {
        var pids = GetProcessIds("gearup_booster");
        bool processRunning = pids.Count > 0;
        bool gameRunning = !string.IsNullOrWhiteSpace(gameExecutable) &&
            IsProcessRunning(Path.GetFileNameWithoutExtension(gameExecutable.Trim()));
        bool driverRunning = IsServiceRunning("gunetfilter");

        var wifi = WifiInfo.FindWifi();
        bool wifiConnected = wifi != null;
        bool gwOk = wifi != null && (string.IsNullOrEmpty(wifi.Gateway) || WifiInfo.PingGateway(wifi.Address, wifi.Gateway));

        int relayTcp = 0, localProxy = 0, pendingSyn = 0, udpEndpoints = 0;
        if (processRunning)
        {
            InspectTcpTable(pids, out relayTcp, out localProxy, out pendingSyn);
            udpEndpoints = CountUdpEndpoints(pids);
        }

        return new(processRunning, driverRunning, gameRunning, wifiConnected, gwOk,
            relayTcp, localProxy, pendingSyn, udpEndpoints);
    }

    static HashSet<int> GetProcessIds(string processName)
    {
        var set = new HashSet<int>();
        Process[] procs = Array.Empty<Process>();
        try
        {
            procs = Process.GetProcessesByName(processName);
            foreach (var p in procs) set.Add(p.Id);
        }
        catch { }
        finally
        {
            foreach (var p in procs) { try { p.Dispose(); } catch { } }
        }
        return set;
    }

    static bool IsProcessRunning(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        Process[] procs = Array.Empty<Process>();
        try
        {
            procs = Process.GetProcessesByName(processName);
            return procs.Length > 0;
        }
        catch { return false; }
        finally
        {
            foreach (var p in procs) { try { p.Dispose(); } catch { } }
        }
    }

    static bool IsServiceRunning(string serviceName)
    {
        IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero) return false;
        try
        {
            IntPtr svc = OpenServiceW(scm, serviceName, ServiceQueryStatus);
            if (svc == IntPtr.Zero) return false;
            try
            {
                return QueryServiceStatus(svc, out var status) && status.dwCurrentState == ServiceRunning;
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    static void InspectTcpTable(HashSet<int> pids, out int relayTcp, out int localProxy, out int pendingSyn)
    {
        relayTcp = 0;
        localProxy = 0;
        pendingSyn = 0;
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
        if (size <= 4) return;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, AfInet, TcpTableOwnerPidAll, 0) != 0) return;
            int count = Marshal.ReadInt32(buf, 0);
            if (count <= 0 || 4L + count * 24L > size) return;
            for (int i = 0; i < count; i++)
            {
                int off = 4 + i * 24;
                int pid = Marshal.ReadInt32(buf, off + 20);
                if (!pids.Contains(pid)) continue;
                int state = Marshal.ReadInt32(buf, off);
                uint localAddr = (uint)Marshal.ReadInt32(buf, off + 4);
                int localPort = NetPort((uint)Marshal.ReadInt32(buf, off + 8));
                uint remoteAddr = (uint)Marshal.ReadInt32(buf, off + 12);
                int remotePort = NetPort((uint)Marshal.ReadInt32(buf, off + 16));

                bool isLoopback = (localAddr & 0xFF) == 127 && (remoteAddr & 0xFF) == 127;
                bool hasRemote = remoteAddr != 0 && (remoteAddr & 0xFF) != 127;

                if (state == TcpStateEstablished)
                {
                    if (isLoopback && (localPort == 1111 || remotePort == 1111))
                        localProxy++;
                    else if (hasRemote && remotePort is not (80 or 443))
                        relayTcp++;
                }
                else if (state == TcpStateSynSent && hasRemote && remotePort is not (80 or 443))
                {
                    pendingSyn++;
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    static int CountUdpEndpoints(HashSet<int> pids)
    {
        int size = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref size, false, AfInet, UdpTableOwnerPid, 0);
        if (size <= 4) return 0;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedUdpTable(buf, ref size, false, AfInet, UdpTableOwnerPid, 0) != 0) return 0;
            int count = Marshal.ReadInt32(buf, 0);
            if (count <= 0 || 4L + count * 12L > size) return 0;
            int total = 0;
            for (int i = 0; i < count; i++)
            {
                int off = 4 + i * 12;
                int pid = Marshal.ReadInt32(buf, off + 8);
                if (!pids.Contains(pid)) continue;
                uint localAddr = (uint)Marshal.ReadInt32(buf, off);
                int localPort = NetPort((uint)Marshal.ReadInt32(buf, off + 4));
                if ((localAddr & 0xFF) != 127 && localPort is not (1111 or 1112 or 1096))
                    total++;
            }
            return total;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    static int NetPort(uint raw) => (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));

    [StructLayout(LayoutKind.Sequential)]
    struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedUdpTable(IntPtr pUdpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool CloseServiceHandle(IntPtr hSCObject);
}
