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
    int UdpRelayEndpoints,
    int GatewayRttMs = -1,
    bool TunnelStalled = false);

record GearUpStatus(
    GearUpState State,
    string ShortText,
    string Detail,
    int RelayCount,
    bool WifiOk,
    bool StateChanged,
    bool GameRunning = false,
    bool LocalWifiLag = false);

interface IGearUpProbe
{
    GearUpProbeSnapshot Probe(string gameExecutable);
    GearUpProbeSnapshot Probe(string gameExecutable, bool pingGateway) => Probe(gameExecutable);
}

sealed class GearUpMonitor
{
    readonly IGearUpProbe probe;
    GearUpState lastState = GearUpState.NotRunning;
    string lastShort = "Chưa mở";
    string lastDetail = "";
    bool lastGameRunning;
    bool lastLocalWifiLag;
    bool wasBoosting;
    int consecutiveDisconnectTicks;
    int consecutiveWifiFailTicks;
    int consecutiveHighRttTicks;

    public GearUpMonitor(IGearUpProbe probe) => this.probe = probe;

    public GearUpStatus LastStatus => new(lastState, lastShort, lastDetail, 0, true, false, lastGameRunning, lastLocalWifiLag);

    public GearUpStatus Poll(string gameExecutable, bool pingGateway = true) => Evaluate(probe.Probe(gameExecutable, pingGateway));

    public GearUpStatus Evaluate(GearUpProbeSnapshot snap)
    {
        bool wifiOk = snap.WifiConnected && snap.GatewayReachable;
        consecutiveWifiFailTicks = wifiOk ? 0 : consecutiveWifiFailTicks + 1;

        bool hasActiveBoost = snap.ProcessRunning && snap.DriverRunning &&
            (snap.LocalProxyEstablished >= 1 || (snap.RelayTcpEstablished >= 3 && snap.UdpRelayEndpoints >= 4));

        if (wifiOk && hasActiveBoost && snap.GatewayRttMs > 40)
            consecutiveHighRttTicks++;
        else
            consecutiveHighRttTicks = 0;

        bool localWifiLag = wifiOk && hasActiveBoost && !snap.TunnelStalled && consecutiveHighRttTicks >= 2;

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
        else if (snap.TunnelStalled && hasActiveBoost && wifiOk)
        {
            wasBoosting = true;
            consecutiveDisconnectTicks = 0;
            nextState = GearUpState.ConnectionError;
            shortText = "Đường hầm GearUP bị treo (0 B/s)!";
            detail = "Đường hầm GearUP bị treo (0 B/s)!";
        }
        else if (hasActiveBoost && wifiOk)
        {
            wasBoosting = true;
            consecutiveDisconnectTicks = 0;
            nextState = GearUpState.Boosting;
            if (localWifiLag)
            {
                shortText = $"Boost · Wi-Fi nội bộ lag ({snap.GatewayRttMs} ms > 40 ms)";
                detail = $"Wi-Fi nội bộ lag ({snap.GatewayRttMs} ms > 40 ms) — ping tới Router cao (không phải lỗi GearUP).";
            }
            else
            {
                shortText = snap.RelayTcpEstablished >= 2
                    ? $"Đang Boost ổn định ({snap.RelayTcpEstablished} relay)"
                    : "Đang Boost ổn định";
                detail = $"GearUP hoạt động bình thường ({snap.RelayTcpEstablished} TCP relay · {snap.UdpRelayEndpoints} cổng UDP).";
            }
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
            localWifiLag != lastLocalWifiLag ||
            (nextState == GearUpState.ConnectionError && !string.Equals(detail, lastDetail, StringComparison.Ordinal));
        lastState = nextState;
        lastShort = shortText;
        lastDetail = detail;
        lastGameRunning = snap.GameRunning;
        lastLocalWifiLag = localWifiLag;

        return new(nextState, shortText, detail, snap.RelayTcpEstablished, wifiOk, changed, snap.GameRunning, localWifiLag);
    }
}

internal sealed class TunnelStallTracker
{
    ulong? lastIoBytes;
    int zeroIoTicks;

    public bool Update(bool active, ulong? totalIoBytes, int localProxyEstablished)
    {
        if (!active || totalIoBytes == null)
        {
            lastIoBytes = null;
            zeroIoTicks = 0;
            return false;
        }
        if (lastIoBytes == null || totalIoBytes.Value < lastIoBytes.Value)
        {
            lastIoBytes = totalIoBytes.Value;
            zeroIoTicks = 0;
            return false;
        }
        ulong delta = totalIoBytes.Value - lastIoBytes.Value;
        lastIoBytes = totalIoBytes.Value;
        if (delta > 0)
        {
            zeroIoTicks = 0;
            return false;
        }
        zeroIoTicks++;
        int threshold = localProxyEstablished >= 1 ? 3 : 10;
        return zeroIoTicks >= threshold;
    }
}

sealed class WindowsGearUpProbe : IGearUpProbe
{
    const int AfInet = 2;
    const int AfInet6 = 23;
    const uint ErrorInsufficientBuffer = 122;
    const int TcpTableOwnerPidAll = 5;
    const int UdpTableOwnerPid = 1;
    const int TcpStateSynSent = 3;
    const int TcpStateEstablished = 5;
    const uint ScManagerConnect = 0x0001;
    const uint ServiceQueryStatus = 0x0004;
    const uint ServiceRunning = 4;
    const uint ProcessQueryLimitedInformation = 0x1000;

    readonly TunnelStallTracker stallTracker = new();

    public GearUpProbeSnapshot Probe(string gameExecutable) => Probe(gameExecutable, pingGateway: true);

    public GearUpProbeSnapshot Probe(string gameExecutable, bool pingGateway)
    {
        var pids = GetProcessIds("gearup_booster");
        bool processRunning = pids.Count > 0;
        bool gameRunning = IsAnyGameRunning(gameExecutable);
        bool driverRunning = IsServiceRunning("gunetfilter");

        var wifi = WifiInfo.FindWifi();
        bool wifiConnected = wifi != null;
        bool gwOk = wifiConnected;
        int gwRtt = -1;
        if (wifi != null && !string.IsNullOrEmpty(wifi.Gateway) && pingGateway)
        {
            var ping = WifiInfo.PingGatewayEx(wifi.Address, wifi.Gateway);
            gwOk = ping.Success;
            gwRtt = ping.RttMs;
        }

        int relayTcp = 0, localProxy = 0, pendingSyn = 0, udpEndpoints = 0;
        if (processRunning)
        {
            InspectTcpTable(pids, out relayTcp, out localProxy, out pendingSyn);
            udpEndpoints = CountUdpEndpoints(pids);
        }

        bool hasActiveBoost = processRunning && driverRunning &&
            (localProxy >= 1 || (relayTcp >= 3 && udpEndpoints >= 4));
        ulong? ioBytes = gameRunning && hasActiveBoost ? ReadProcessIoTotal(pids) : null;
        bool tunnelStalled = stallTracker.Update(gameRunning && hasActiveBoost, ioBytes, localProxy);

        return new(processRunning, driverRunning, gameRunning, wifiConnected, gwOk,
            relayTcp, localProxy, pendingSyn, udpEndpoints, gwRtt, tunnelStalled);
    }

    static bool IsAnyGameRunning(string gameExecutable)
    {
        foreach (string exe in OptimizerSettings.ParseGameExecutables(gameExecutable))
        {
            string procName = Path.GetFileNameWithoutExtension(exe);
            if (!string.IsNullOrWhiteSpace(procName) && IsProcessRunning(procName))
                return true;
        }
        return false;
    }

    static ulong? ReadProcessIoTotal(HashSet<int> pids)
    {
        if (pids.Count == 0) return null;
        ulong total = 0;
        bool anyRead = false;
        foreach (int pid in pids)
        {
            IntPtr hProc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (hProc == IntPtr.Zero) continue;
            try
            {
                if (GetProcessIoCounters(hProc, out var io))
                {
                    total += io.ReadTransferCount + io.WriteTransferCount;
                    anyRead = true;
                }
            }
            finally { CloseHandle(hProc); }
        }
        return anyRead ? total : null;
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
        int rTcp = 0, lProxy = 0, pSyn = 0;
        QueryTableWithRetry(AfInet, TcpTableOwnerPidAll, isTcp: true, (buf, size) =>
        {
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

                ClassifyTcpRow(state, localPort, remotePort, isLoopback, hasRemote, ref rTcp, ref lProxy, ref pSyn);
            }
        });

        QueryTableWithRetry(AfInet6, TcpTableOwnerPidAll, isTcp: true, (buf, size) =>
        {
            int count = Marshal.ReadInt32(buf, 0);
            if (count <= 0 || 4L + count * 56L > size) return;
            for (int i = 0; i < count; i++)
            {
                int off = 4 + i * 56;
                int pid = Marshal.ReadInt32(buf, off + 52);
                if (!pids.Contains(pid)) continue;
                int state = Marshal.ReadInt32(buf, off + 48);
                int localPort = NetPort((uint)Marshal.ReadInt32(buf, off + 20));
                int remotePort = NetPort((uint)Marshal.ReadInt32(buf, off + 44));

                bool isLoopback = IsIpv6Loopback(buf, off) && IsIpv6Loopback(buf, off + 24);
                bool hasRemote = !IsIpv6UnspecifiedOrLoopback(buf, off + 24);

                ClassifyTcpRow(state, localPort, remotePort, isLoopback, hasRemote, ref rTcp, ref lProxy, ref pSyn);
            }
        });

        relayTcp = rTcp;
        localProxy = lProxy;
        pendingSyn = pSyn;
    }

    static void ClassifyTcpRow(int state, int localPort, int remotePort, bool isLoopback, bool hasRemote,
        ref int relayTcp, ref int localProxy, ref int pendingSyn)
    {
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

    static int CountUdpEndpoints(HashSet<int> pids)
    {
        int total = 0;
        QueryTableWithRetry(AfInet, UdpTableOwnerPid, isTcp: false, (buf, size) =>
        {
            int count = Marshal.ReadInt32(buf, 0);
            if (count <= 0 || 4L + count * 12L > size) return;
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
        });

        QueryTableWithRetry(AfInet6, UdpTableOwnerPid, isTcp: false, (buf, size) =>
        {
            int count = Marshal.ReadInt32(buf, 0);
            if (count <= 0 || 4L + count * 28L > size) return;
            for (int i = 0; i < count; i++)
            {
                int off = 4 + i * 28;
                int pid = Marshal.ReadInt32(buf, off + 24);
                if (!pids.Contains(pid)) continue;
                int localPort = NetPort((uint)Marshal.ReadInt32(buf, off + 20));
                if (!IsIpv6Loopback(buf, off) && localPort is not (1111 or 1112 or 1096))
                    total++;
            }
        });

        return total;
    }

    static void QueryTableWithRetry(int af, int tableClass, bool isTcp, Action<IntPtr, int> parse)
    {
        int size = 0;
        uint firstErr = isTcp
            ? GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, tableClass, 0)
            : GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, tableClass, 0);
        if ((firstErr != 0 && firstErr != ErrorInsufficientBuffer) || size <= 4)
            return;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            int allocSize = size + 256;
            size = allocSize;
            IntPtr buf = Marshal.AllocHGlobal(allocSize);
            try
            {
                uint err = isTcp
                    ? GetExtendedTcpTable(buf, ref size, false, af, tableClass, 0)
                    : GetExtendedUdpTable(buf, ref size, false, af, tableClass, 0);
                if (err == 0)
                {
                    parse(buf, size);
                    return;
                }
                if (err != ErrorInsufficientBuffer)
                    return;
                if (size < allocSize)
                    size = allocSize;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }

    static bool IsIpv6Loopback(IntPtr buf, int offset)
    {
        long hi = Marshal.ReadInt64(buf, offset);
        if (hi != 0) return false;
        uint w2 = (uint)Marshal.ReadInt32(buf, offset + 8);
        byte b12 = Marshal.ReadByte(buf, offset + 12);
        byte b13 = Marshal.ReadByte(buf, offset + 13);
        byte b14 = Marshal.ReadByte(buf, offset + 14);
        byte b15 = Marshal.ReadByte(buf, offset + 15);
        // ::1
        if (w2 == 0 && b12 == 0 && b13 == 0 && b14 == 0 && b15 == 1) return true;
        // ::ffff:127.x.x.x (little-endian uint32 at +8 has 0x0000 in bytes 8..9 and 0xFF,0xFF in bytes 10..11)
        return Marshal.ReadByte(buf, offset + 8) == 0 &&
               Marshal.ReadByte(buf, offset + 9) == 0 &&
               Marshal.ReadByte(buf, offset + 10) == 0xFF &&
               Marshal.ReadByte(buf, offset + 11) == 0xFF &&
               b12 == 127;
    }

    static bool IsIpv6UnspecifiedOrLoopback(IntPtr buf, int offset)
    {
        long hi = Marshal.ReadInt64(buf, offset);
        long lo = Marshal.ReadInt64(buf, offset + 8);
        if (hi == 0 && lo == 0) return true;
        if (IsIpv6Loopback(buf, offset)) return true;
        // ::ffff:0.0.0.0
        return hi == 0 &&
               Marshal.ReadByte(buf, offset + 8) == 0 &&
               Marshal.ReadByte(buf, offset + 9) == 0 &&
               Marshal.ReadByte(buf, offset + 10) == 0xFF &&
               Marshal.ReadByte(buf, offset + 11) == 0xFF &&
               Marshal.ReadInt32(buf, offset + 12) == 0;
    }

    static int NetPort(uint raw) => (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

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

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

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
