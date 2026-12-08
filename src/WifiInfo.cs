using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace WiFiGameOptimizer;

record WifiAdapter(Guid Id, string Name, string Description, int Index, string Address, string Gateway, double? LinkMbps);

record WifiRadioStatus(string? Band, int? Channel, bool IsDfs, int? Rssi, int? Signal,
    double? RxMbps, double? TxMbps, string? PhyType, string? Bssid, string? Ssid, string Detail);

static class WifiInfo
{
    const int Quality = 19, ChannelOpcode = 8, CurrentConnection = 7, RssiOpcode = 0x10000102;

    public static bool IsAdmin
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static WifiAdapter? FindWifi()
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 ||
                adapter.OperationalStatus != OperationalStatus.Up ||
                !adapter.Supports(NetworkInterfaceComponent.IPv4) ||
                !Guid.TryParse(adapter.Id, out var id))
                continue;
            try
            {
                var props = adapter.GetIPProperties();
                int index = props.GetIPv4Properties().Index;
                var addresses = props.UnicastAddresses
                    .Where(a => IsValidV4(a.Address) && !a.Address.GetAddressBytes().Take(2).SequenceEqual(new byte[] { 169, 254 }))
                    .ToArray();
                if (addresses.Length == 0) continue;
                string addr = addresses[0].Address.ToString();
                string gw = props.GatewayAddresses.Select(a => a.Address).FirstOrDefault(IsValidV4)?.ToString() ?? "";
                double? linkMbps = adapter.Speed > 0 ? Math.Round(adapter.Speed / 1_000_000.0, 1) : null;
                return new(id, adapter.Name, adapter.Description, index, addr, gw, linkMbps);
            }
            catch (NetworkInformationException) { }
        }
        return null;
    }

    static bool IsValidV4(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && !address.Equals(IPAddress.Any);

    public static WifiRadioStatus ReadRadio(WifiAdapter adapter, bool includeAp = true)
    {
        uint err = WlanOpenHandle(2, IntPtr.Zero, out _, out var handle);
        if (err != 0)
            return new(null, null, false, null, null, adapter.LinkMbps, adapter.LinkMbps, null, null, null, $"WLAN API · {err}");
        try
        {
            byte[] quality = Query(Quality, out uint qStatus);
            byte[] ch = Query(ChannelOpcode, out _);
            byte[] connection = includeAp ? Query(CurrentConnection, out _) : Array.Empty<byte>();

            int? signal = quality.Length >= 8 ? BitConverter.ToInt32(quality, 4) : null;
            bool singleLink = quality.Length >= 40 && BitConverter.ToInt32(quality, 20) == 1;
            int? frequency = singleLink ? BitConverter.ToInt32(quality, 28) : null;
            if (frequency >= 1000000) frequency /= 1000;

            byte[] rssiBytes = singleLink ? Array.Empty<byte>() : Query(RssiOpcode, out _);
            int? rssi = singleLink ? BitConverter.ToInt32(quality, 36)
                : rssiBytes.Length >= 4 ? BitConverter.ToInt32(rssiBytes, 0) : null;
            int? channel = ch.Length >= 4 ? BitConverter.ToInt32(ch, 0) : null;

            string? ssid = null, bssid = null, phy = null;
            double? rxMbps = null, txMbps = null;
            if (connection.Length >= 600)
            {
                int ssidLen = Math.Clamp(BitConverter.ToInt32(connection, 520), 0, 32);
                ssid = Encoding.UTF8.GetString(connection, 524, ssidLen);
                bssid = Convert.ToHexString(connection.AsSpan(560, 6));
                phy = PhyName(BitConverter.ToInt32(connection, 568));
                signal ??= BitConverter.ToInt32(connection, 576);
                uint rxRate = BitConverter.ToUInt32(connection, 580);
                uint txRate = BitConverter.ToUInt32(connection, 584);
                if (rxRate > 0) rxMbps = Math.Round(rxRate / 1000.0, 1);
                if (txRate > 0) txMbps = Math.Round(txRate / 1000.0, 1);
            }
            if (rxMbps == null && txMbps == null && adapter.LinkMbps is > 0)
            {
                rxMbps = adapter.LinkMbps;
                txMbps = adapter.LinkMbps;
            }

            string? band = frequency switch
            {
                >= 2400 and < 2500 => "2,4 GHz",
                >= 4900 and < 5925 => "5 GHz",
                >= 5925 and < 7200 => "6 GHz",
                _ => null
            };
            bool isDfs = channel is >= 52 and <= 144 && (frequency is null || frequency is >= 4900 and < 5925);

            return new(
                band,
                channel is > 0 ? channel : null,
                isDfs,
                rssi is < 0 and >= -120 ? rssi : null,
                signal is >= 0 and <= 100 ? signal : null,
                rxMbps, txMbps, phy, bssid, ssid,
                qStatus == 0 ? "OK" : $"WLAN · {qStatus}");

            byte[] Query(int opcode, out uint code)
            {
                Guid guid = adapter.Id;
                code = WlanQueryInterface(handle, ref guid, opcode, IntPtr.Zero, out int length, out IntPtr data, out _);
                if (code != 0 || data == IntPtr.Zero) return Array.Empty<byte>();
                try
                {
                    if (length is <= 0 or > 65536) return Array.Empty<byte>();
                    var bytes = new byte[length];
                    Marshal.Copy(data, bytes, 0, length);
                    return bytes;
                }
                finally { WlanFreeMemory(data); }
            }
        }
        finally { WlanCloseHandle(handle, IntPtr.Zero); }
    }

    public static bool PingGateway(string sourceIp, string gatewayIp)
    {
        if (!IPAddress.TryParse(sourceIp, out var src) || !IPAddress.TryParse(gatewayIp, out var dst))
            return false;
        IntPtr handle = IcmpCreateFile();
        if (handle == new IntPtr(-1)) return false;
        var reply = new byte[256];
        try
        {
            uint srcV4 = BitConverter.ToUInt32(src.GetAddressBytes());
            uint dstV4 = BitConverter.ToUInt32(dst.GetAddressBytes());
            uint count = IcmpSendEcho2Ex(handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                srcV4, dstV4, new byte[16], 16, IntPtr.Zero, reply, (uint)reply.Length, 850);
            int status = count > 0 ? BitConverter.ToInt32(reply, 4) : -1;
            return count > 0 && status == 0;
        }
        finally { IcmpCloseHandle(handle); }
    }

    static string? PhyName(int phy) => phy switch
    {
        4 => "802.11a",
        5 => "802.11b",
        6 => "802.11g",
        7 => "Wi-Fi 4",
        8 => "Wi-Fi 5",
        10 => "Wi-Fi 6",
        11 => "Wi-Fi 7",
        _ => null
    };

    [DllImport("iphlpapi.dll", SetLastError = true)] static extern IntPtr IcmpCreateFile();
    [DllImport("iphlpapi.dll")] static extern bool IcmpCloseHandle(IntPtr handle);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint IcmpSendEcho2Ex(IntPtr handle, IntPtr evt, IntPtr callback, IntPtr context, uint source,
        uint dest, byte[] payload, ushort size, IntPtr options, [Out] byte[] reply, uint replySize, uint timeout);
    [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
    [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr handle, ref Guid id, int opcode, IntPtr reserved,
        out int size, out IntPtr data, out int valueType);
}
