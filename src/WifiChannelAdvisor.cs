using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WiFiGameOptimizer;

record WifiBss(string Ssid, string Bssid, string Band, int Channel, int FrequencyMhz,
    int WidthMhz, int Rssi, int LinkQuality, string PhyType, bool IsDfs, bool IsCurrent,
    int? QbssUtilPct = null, bool? HasWmm = null);

record ChannelScore(string Band, int Channel, bool IsDfs, int CoChannelAps, int OverlapAps,
    int StrongestRssi, double InterferenceScore, bool IsCurrent, string Note);

record WifiChannelReport(DateTimeOffset Time, string AdapterName, string? CurrentBssid, int? CurrentChannel,
    string? CurrentBand, bool CurrentIsDfs, WifiBss[] Networks, ChannelScore[] Scores5Ghz,
    ChannelScore[] Scores24Ghz, string Recommendation, string Detail);

static class WifiChannelAdvisor
{
    static readonly int[] Channels24 = { 1, 6, 11 };
    static readonly int[] Channels5 =
    {
        36, 40, 44, 48,
        52, 56, 60, 64,
        100, 104, 108, 112,
        116, 120, 124, 128,
        132, 136, 140, 144,
        149, 153, 157, 161, 165
    };

    public static async Task<WifiChannelReport> Scan(WifiAdapter wifi, bool activeScan, CancellationToken cancel)
    {
        var current = WifiInfo.ReadRadio(wifi, includeAp: true);
        uint err = WlanOpenHandle(2, IntPtr.Zero, out _, out var handle);
        if (err != 0)
        {
            return new(DateTimeOffset.UtcNow, wifi.Name, current.Bssid, current.Channel, current.Band,
                current.IsDfs, Array.Empty<WifiBss>(), Array.Empty<ChannelScore>(), Array.Empty<ChannelScore>(),
                "Không mở được WLAN API để đọc phổ sóng.", $"WLAN API · {err}");
        }

        try
        {
            Guid guid = wifi.Id;
            if (activeScan)
            {
                WlanScan(handle, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                await Task.Delay(3500, cancel);
            }

            uint bssErr = WlanGetNetworkBssList(handle, ref guid, IntPtr.Zero, 3, false, IntPtr.Zero, out IntPtr bssListPtr);
            if (bssErr != 0 || bssListPtr == IntPtr.Zero)
            {
                string hint = bssErr == 5
                    ? "Windows yêu cầu bật Quyền vị trí (Location Services) cho ứng dụng desktop."
                    : $"WlanGetNetworkBssList · {bssErr}";
                return new(DateTimeOffset.UtcNow, wifi.Name, current.Bssid, current.Channel, current.Band,
                    current.IsDfs, Array.Empty<WifiBss>(), Array.Empty<ChannelScore>(), Array.Empty<ChannelScore>(),
                    "Chưa đọc được danh sách Wi-Fi xung quanh.", hint);
            }

            try
            {
                int totalSize = Marshal.ReadInt32(bssListPtr, 0);
                int count = Marshal.ReadInt32(bssListPtr, 4);
                if (totalSize < 8 || count < 0 || 8L + count * 360L > totalSize)
                {
                    return new(DateTimeOffset.UtcNow, wifi.Name, current.Bssid, current.Channel, current.Band,
                        current.IsDfs, Array.Empty<WifiBss>(), Array.Empty<ChannelScore>(), Array.Empty<ChannelScore>(),
                        "Dữ liệu BSS không hợp lệ.", $"totalSize={totalSize}, count={count}");
                }

                byte[] raw = new byte[totalSize];
                Marshal.Copy(bssListPtr, raw, 0, totalSize);
                var parsed = ParseBssList(raw, current.Bssid);
                return Analyze(parsed, current.Bssid, current.Channel, current.Band, wifi.Name);
            }
            finally { WlanFreeMemory(bssListPtr); }
        }
        finally { WlanCloseHandle(handle, IntPtr.Zero); }
    }

    internal static WifiBss[] ParseBssList(ReadOnlySpan<byte> raw, string? currentBssid)
    {
        if (raw.Length < 8) return Array.Empty<WifiBss>();
        int totalSize = BitConverter.ToInt32(raw[..4]);
        int count = BitConverter.ToInt32(raw.Slice(4, 4));
        if (totalSize > raw.Length || count <= 0 || 8L + count * 360L > totalSize)
            return Array.Empty<WifiBss>();

        var list = new List<WifiBss>(count);
        for (int i = 0; i < count; i++)
        {
            int entry = 8 + i * 360;
            int ssidLen = Math.Clamp(BitConverter.ToInt32(raw.Slice(entry, 4)), 0, 32);
            string ssid = ssidLen == 0 ? "(Ẩn SSID)" : Encoding.UTF8.GetString(raw.Slice(entry + 4, ssidLen));
            string bssid = Convert.ToHexString(raw.Slice(entry + 40, 6));
            int phy = BitConverter.ToInt32(raw.Slice(entry + 52, 4));
            int rssi = BitConverter.ToInt32(raw.Slice(entry + 56, 4));
            int quality = (int)Math.Clamp(BitConverter.ToUInt32(raw.Slice(entry + 60, 4)), 0, 100);
            int freqMhz = (int)(BitConverter.ToUInt32(raw.Slice(entry + 92, 4)) / 1000);
            uint ieOffset = BitConverter.ToUInt32(raw.Slice(entry + 352, 4));
            uint ieSize = BitConverter.ToUInt32(raw.Slice(entry + 356, 4));

            var (band, channel) = FrequencyToChannel(freqMhz);
            if (channel <= 0) continue;

            int width = 20;
            int? qbssUtilPct = null;
            bool? hasWmm = null;
            long absIe = (long)entry + ieOffset;
            if (ieSize > 0 && absIe >= entry + 360 && absIe + ieSize <= totalSize)
                (width, qbssUtilPct, hasWmm) = ParseIes(raw.Slice((int)absIe, (int)ieSize), band);

            bool isDfs = band == "5 GHz" && channel is >= 52 and <= 144;
            bool isCurrent = !string.IsNullOrEmpty(currentBssid) && bssid.Equals(currentBssid, StringComparison.OrdinalIgnoreCase);
            list.Add(new(ssid, bssid, band, channel, freqMhz, width, rssi, quality, PhyLabel(phy), isDfs, isCurrent, qbssUtilPct, hasWmm));
        }
        return list.OrderByDescending(n => n.IsCurrent).ThenByDescending(n => n.Rssi).ToArray();
    }

    internal static int ParseIeChannelWidth(ReadOnlySpan<byte> ies, string band = "5 GHz") =>
        ParseIes(ies, band).WidthMhz;

    internal static (int WidthMhz, int? QbssUtilPct, bool? HasWmm) ParseIes(ReadOnlySpan<byte> ies, string band = "5 GHz")
    {
        int width = 20;
        int? qbssUtilPct = null;
        bool hasWmm = false;
        int pos = 0;
        while (pos + 2 <= ies.Length)
        {
            byte id = ies[pos];
            byte len = ies[pos + 1];
            pos += 2;
            if (pos + len > ies.Length) break;
            var body = ies.Slice(pos, len);
            if (id == 11 && len >= 5)
            {
                qbssUtilPct = (int)Math.Round(body[2] * 100.0 / 255.0);
            }
            else if (id == 221 && len >= 7 && body[0] == 0x00 && body[1] == 0x50 && body[2] == 0xF2 && body[3] == 0x02)
            {
                hasWmm = true;
            }
            else if (id == 61 && len >= 2 && (body[1] & 0x03) != 0)
            {
                width = Math.Max(width, 40);
            }
            else if (band != "2,4 GHz" && id == 192 && len >= 1)
            {
                if (body[0] == 1) width = Math.Max(width, 80);
                else if (body[0] is 2 or 3) width = Math.Max(width, 160);
            }
            else if (band != "2,4 GHz" && id == 255 && len >= 3 && body[0] == 106)
            {
                int cw = body[2] & 0x07;
                width = cw switch { >= 4 => 320, 3 => Math.Max(width, 160), 2 => Math.Max(width, 80), 1 => Math.Max(width, 40), _ => width };
            }
            pos += len;
        }
        int finalWidth = band == "2,4 GHz" ? Math.Min(width, 40) : width;
        bool? finalHasWmm = ies.Length > 0 ? hasWmm : null;
        return (finalWidth, qbssUtilPct, finalHasWmm);
    }

    internal static (string Band, int Channel) FrequencyToChannel(int freqMhz) => freqMhz switch
    {
        >= 2412 and <= 2472 => ("2,4 GHz", (freqMhz - 2407) / 5),
        2484 => ("2,4 GHz", 14),
        >= 5000 and <= 5925 => ("5 GHz", (freqMhz - 5000) / 5),
        >= 5955 and <= 7115 => ("6 GHz", (freqMhz - 5950) / 5),
        _ => ("Khác", 0)
    };

    public static WifiChannelReport Analyze(WifiBss[] networks, string? currentBssid, int? currentChannel,
        string? currentBand, string adapterName)
    {
        var neighbors = networks.Where(n => !n.IsCurrent &&
            (string.IsNullOrEmpty(currentBssid) || !n.Bssid.Equals(currentBssid, StringComparison.OrdinalIgnoreCase))).ToArray();

        var scores5 = Score5Ghz(neighbors, currentChannel, currentBand).OrderBy(s => s.InterferenceScore).ThenBy(s => s.Channel).ToArray();
        var scores24 = Score24Ghz(neighbors, currentChannel, currentBand).OrderBy(s => s.InterferenceScore).ThenBy(s => s.Channel).ToArray();

        bool currentDfs = currentBand == "5 GHz" && currentChannel is >= 52 and <= 144;
        var clean5 = scores5.Where(s => !s.IsDfs).Take(2).ToArray();
        string rec;
        if (networks.Length == 0)
            rec = "Chưa có dữ liệu AP lân cận. Bật Quyền vị trí Windows hoặc thử Quét chủ động.";
        else if (currentBand == "2,4 GHz")
            rec = $"Đang dùng 2,4 GHz (dễ nhiễu). Chuyển router/Windows sang 5 GHz, ưu tiên kênh {string.Join(" hoặc ", clean5.Select(c => c.Channel))} (non-DFS).";
        else if (currentDfs && currentChannel.HasValue)
            rec = $"CẢNH BÁO: Kênh {currentChannel} thuộc dải DFS (dễ giật/đổi kênh khi gặp radar). Đổi router sang non-DFS: kênh {string.Join(" hoặc ", clean5.Select(c => c.Channel))}.";
        else if (clean5.Length > 0)
        {
            var cur = scores5.FirstOrDefault(s => s.IsCurrent);
            var best = clean5[0];
            rec = cur != null && best.Channel != cur.Channel && cur.InterferenceScore - best.InterferenceScore >= 12
                ? $"Kênh {cur.Channel} đang bị nhiễu ({cur.CoChannelAps} AP cùng kênh). Nên đổi router sang kênh {best.Channel} (hoặc {clean5.ElementAtOrDefault(1)?.Channel ?? best.Channel})."
                : $"Kênh {currentChannel?.ToString() ?? best.Channel.ToString()} đang ổn định (non-DFS). Dự phòng sạch nhất: kênh {string.Join(", ", clean5.Select(c => c.Channel))}.";
        }
        else rec = "Đã hoàn tất phân tích phổ sóng.";

        var currentAp = networks.FirstOrDefault(n => n.IsCurrent) ??
            (!string.IsNullOrEmpty(currentBssid)
                ? networks.FirstOrDefault(n => n.Bssid.Equals(currentBssid, StringComparison.OrdinalIgnoreCase))
                : null);
        string wmmWarn = currentAp?.HasWmm == false
            ? " CẢNH BÁO: AP tắt WMM (gói ưu tiên DSCP có thể bị bỏ qua)."
            : "";

        string detail = $"Đọc {networks.Length} điểm phát ({neighbors.Length} AP hàng xóm). Router: ưu tiên non-DFS (36-48 hoặc 149-161), độ rộng 80 MHz, bật WMM.{wmmWarn}";
        return new(DateTimeOffset.UtcNow, adapterName, currentBssid, currentChannel, currentBand, currentDfs,
            networks, scores5, scores24, rec, detail);
    }

    static IEnumerable<ChannelScore> Score5Ghz(WifiBss[] neighbors, int? currentChannel, string? currentBand)
    {
        var aps5 = neighbors.Where(n => n.Band == "5 GHz").ToArray();
        foreach (int ch in Channels5)
        {
            bool dfs = ch is >= 52 and <= 144;
            int co = 0, overlap = 0, strongest = -100;
            double penalty = dfs ? 40.0 : ch == 165 ? 15.0 : 0.0;
            int group = Band80Group(ch);
            int group160 = Band160Group(ch);
            foreach (var ap in aps5)
            {
                double weight = Math.Clamp((Math.Clamp(ap.Rssi, -95, -30) + 95) / 65.0, 0.1, 1.0);
                bool isCo = ap.Channel == ch;
                bool isOverlap = !isCo && (
                    (ap.WidthMhz >= 40 && group != 0 && Band80Group(ap.Channel) == group) ||
                    (ap.WidthMhz >= 160 && group160 != 0 && Band160Group(ap.Channel) == group160));
                if (isCo)
                {
                    co++;
                    strongest = Math.Max(strongest, ap.Rssi);
                    penalty += weight * 25.0;
                }
                else if (isOverlap)
                {
                    overlap++;
                    strongest = Math.Max(strongest, ap.Rssi);
                    penalty += weight * (ap.WidthMhz >= 160 ? 16.0 : ap.WidthMhz >= 80 ? 14.0 : 9.0);
                }
                if ((isCo || isOverlap) && ap.QbssUtilPct is > 0)
                    penalty += (Math.Clamp(ap.QbssUtilPct.Value, 0, 100) / 100.0) * 18.0;
            }
            bool isCur = currentBand == "5 GHz" && currentChannel == ch;
            string note = dfs ? "DFS (tránh nếu có thể)"
                : ch == 165 ? "Non-DFS · chỉ 20 MHz (hẹp hơn 80 MHz)"
                : co == 0 && overlap == 0 ? "Sạch · Non-DFS 80MHz" : $"Non-DFS · {co} cùng / {overlap} chồng lấn";
            yield return new("5 GHz", ch, dfs, co, overlap, co + overlap > 0 ? strongest : -100, Math.Round(penalty, 1), isCur, note);
        }
    }

    static IEnumerable<ChannelScore> Score24Ghz(WifiBss[] neighbors, int? currentChannel, string? currentBand)
    {
        var aps24 = neighbors.Where(n => n.Band == "2,4 GHz").ToArray();
        foreach (int ch in Channels24)
        {
            int co = 0, overlap = 0, strongest = -100;
            double penalty = 0;
            foreach (var ap in aps24)
            {
                int diff = Math.Abs(ap.Channel - ch);
                if (diff > 4) continue;
                double weight = Math.Clamp((Math.Clamp(ap.Rssi, -95, -30) + 95) / 65.0, 0.1, 1.0);
                strongest = Math.Max(strongest, ap.Rssi);
                if (diff == 0) { co++; penalty += weight * 25.0; }
                else { overlap++; penalty += weight * 25.0 * (5 - diff) / 5.0; }
                if (ap.QbssUtilPct is > 0)
                    penalty += (Math.Clamp(ap.QbssUtilPct.Value, 0, 100) / 100.0) * 18.0;
            }
            bool isCur = currentBand == "2,4 GHz" && currentChannel == ch;
            string note = co == 0 && overlap == 0 ? "Sạch" : $"{co} cùng / {overlap} đè kênh";
            yield return new("2,4 GHz", ch, false, co, overlap, co + overlap > 0 ? strongest : -100, Math.Round(penalty, 1), isCur, note);
        }
    }

    static int Band80Group(int ch) => ch switch
    {
        >= 36 and <= 48 => 1,
        >= 52 and <= 64 => 2,
        >= 100 and <= 112 => 3,
        >= 116 and <= 128 => 4,
        >= 132 and <= 144 => 5,
        >= 149 and <= 161 => 6,
        _ => 0
    };

    static int Band160Group(int ch) => ch switch
    {
        >= 36 and <= 64 => 1,
        >= 100 and <= 128 => 2,
        _ => 0
    };

    static string PhyLabel(int phy) => phy switch
    {
        4 => "802.11a", 5 => "802.11b", 6 => "802.11g",
        7 => "Wi-Fi 4", 8 => "Wi-Fi 5", 10 => "Wi-Fi 6", 11 => "Wi-Fi 7",
        _ => "Không rõ"
    };

    [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
    [DllImport("wlanapi.dll")] static extern uint WlanScan(IntPtr handle, ref Guid interfaceGuid, IntPtr dot11Ssid, IntPtr ieData, IntPtr reserved);
    [DllImport("wlanapi.dll")] static extern uint WlanGetNetworkBssList(IntPtr handle, ref Guid interfaceGuid, IntPtr dot11Ssid,
        int bssType, bool securityEnabled, IntPtr reserved, out IntPtr bssList);
}
