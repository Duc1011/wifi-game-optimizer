# Wi-Fi Game Optimizer `v1.2`

Ứng dụng Windows 10/11 64-bit (WinForms .NET 8 / x64, zero NuGet) tối giản **1 màn hình ghim Taskbar — 1 chạm tối ưu mạng Wi-Fi cho chơi game**, tương thích đa hãng card Wi-Fi (**Intel, Realtek, MediaTek, Qualcomm/Killer, Broadcom**), dùng được cho **mọi tựa game** (và tự động hỗ trợ **GearUP Booster** nếu có cài), tuyệt đối **không bloat / không thêm tab đo đạc** và **chống placebo 100%**.

> **Tải bản Release (chạy ngay trên mọi máy Windows 10/11 64-bit):**
> - **`WiFiGameOptimizer-v1.2.0-win-x64-Standalone.exe`** *(khuyên dùng — 1 tệp duy nhất, đã gói sẵn .NET 8 Runtime, tải về chạy ngay trên mọi máy không cần cài thêm gì)*.
> - **`WiFiGameOptimizer-v1.2.0-win-x64-Portable.zip`** *(giống Standalone kèm hướng dẫn nhanh)*.
> - **`WiFiGameOptimizer-v1.2.0-win-x64-Lite.zip`** *(bản nhẹ dành cho máy đã cài sẵn .NET 8 Desktop Runtime)*.
> - Tải tại: https://github.com/Duc1011/wifi-game-optimizer/releases
> - *Lưu ý:* Nếu Windows SmartScreen hiện cảnh báo lần đầu, chọn **More info → Run anyway** (app mã nguồn mở, không ký số thương mại; có thể kiểm tra hash bằng `SHA256SUMS.txt`).

> **Bảo toàn mốc `v1.0` & `v1.1`:** Mốc `v1.0` được lưu tại commit `b5f2583` (`git tag -a v1.0 b5f2583`), mốc `v1.1` tại nhánh/tag `v1.1`. Bản `v1.2` (`1.2.0`) đọc được đầy đủ tệp cấu hình và sao lưu cũ trong `%LOCALAPPDATA%\WiFiGameOptimizer\`.

---

## 1. Triết lý thiết kế: 1 Màn hình Tối giản & Chống Placebo

- **Giữ nguyên 1 màn hình tối giản (`560×708`):** Không thêm tab biểu đồ, không bảng đo ping/jitter dạng telemetry, không ghi bất kỳ tệp `.jsonl` nào. Cài đặt nâng cao được gom gọn vào nút `⚙` trên Header.
- **Chính sách Anti-Placebo tuyệt đối:**
  - **Không** tự ý đổi DNS hệ thống (`Set-DnsClientServerAddress` / `netsh interface ip set dns`).
  - **Không** ghi `TcpAckFrequency = 1`, `TCPNoDelay`, `NetworkThrottlingIndex`, `SystemResponsiveness` hay các lệnh `netsh int tcp` placebo.
  - **Không** chạm khóa ẩn ngoài `Ndi\params` chuẩn của driver và `NetAdapterRsc` (`Get/Disable/Enable-NetAdapterRsc`).

---

## 2. Tính năng trọng tâm `v1.2`

1. **Wi-Fi Game Mode (`src/WifiGameMode.cs`):**
   - Tắt quét nền Wi-Fi & bật Media Streaming qua `wlanapi.dll` (giữ client handle mở suốt phiên, tự phục hồi handle sau Sleep/Resume hoặc Wi-Fi reconnect via `EnsureApplied`).
   - Đặt Power Plan Wi-Fi = **Max Perf** và tắt **PCIe ASPM (`0/0`)** theo phiên qua `powrprof.dll` (tránh micro-stutter 20–200ms trên RTL8852BE, tự hoàn nguyên khi tắt/thoát/crash).
   - **Chung sống với app khác (1-Click Gaming Optimizer, Windows, tool hãng):** trong suốt phiên, cứ 3,5 giây giữ Wi-Fi = Max Perf và ASPM = Off trên **power plan đang dùng** (đổi plan giữa trận thì plan mới cũng được giữ). Không bao giờ tự kích hoạt lại plan cũ. Khi hoàn nguyên chỉ trả lại giá trị WiFiFix còn đang giữ; giá trị app khác đổi sau đó được giữ nguyên. Khi phát hiện mục trên cùng một plan bị đổi lần thứ ba trong phiên, WiFiFix ngừng giữ mục đó. WiFiFix lưu giá trị gốc trước mỗi lần ghi và giữ lại các mục chưa khôi phục được để thử lại.
2. **Tối ưu Driver Wi-Fi & Tắt WDI RSC (`src/WifiAdapterTuner.cs`):**
   - Chỉnh `Ndi\params` (Realtek/Intel/MediaTek/Qualcomm) + tắt Wi-Fi WDI RSC (`Disable-NetAdapterRsc -IPv4 -IPv6`), kiểm tra Gateway 15s và bảo toàn `nic-backup.json` cũ nếu lỗi trước lúc ghi (`!wrote`).
   - **Chặn rớt trận (`allowAdapterRestart: false`):** Khi Game hoặc GearUP đang chạy (hoặc khi Auto-On), bỏ qua cả chỉnh Driver lẫn RSC để không bao giờ gây `Restart-NetAdapter` giữa trận.
3. **Batch DSCP + Giới hạn tải nền thông minh (`src/GameQos.cs`, `src/BackgroundThrottle.cs`, `src/OptimizerOrchestrator.cs`):**
   - Gộp DSCP (`46 · EF` hoặc `34 · AF41`, `ActiveStore` cho nhiều game `.exe` + `gearup_booster.exe`) và Throttle app nền thành **1 lần gọi PowerShell batch** với cô lập lỗi từng phần.
   - Sửa vòng lặp `Do not use NLA` sau reboot (`SyncActiveState()` xóa `qos-backup.json` và giữ `nla-backup.json` mà không xóa registry giữa các lần boot; `Khôi phục tất cả mặc định` mới hoàn nguyên NLA).
   - Giới hạn app nền gắn thêm `-DSCPAction 8` (`WMM AC_BK`), tự loại trừ toàn bộ Game + `gearup_booster.exe`, kèm tùy chọn chặn tải nền Windows theo phiên (**Wi-Fi Metered `cost=Fixed` + tạm dừng `BITS` user jobs**).
4. **Giám sát Wi-Fi nội bộ vs GearUP/ISP & Gợi ý kênh (`src/WifiInfo.cs`, `src/GearUpMonitor.cs`, `src/WifiChannelAdvisor.cs`):**
   - Đo RTT Ping Gateway (`> 40ms` trong 2 nhịp cảnh báo **Wi-Fi nội bộ lag** mà không báo nhầm lỗi GearUP), hỗ trợ bảng TCP/UDP IPv6 (`AF_INET6`), phát hiện tunnel treo `0 B/s` qua `GetProcessIoCounters`, và lắng nghe `WlanRegisterNotification` bắt nhảy kênh DFS/reconnect tức thì.
   - Gợi ý kênh Router đọc thêm `IE 11` (QBSS Channel Utilization), `IE 221` (`WMM IE`), và tính đúng chồng lấn băng thông **160 MHz** (`36..64`, `100..128`).
5. **Trải nghiệm 0 chạm & Hiệu năng nền (`src/MainForm.cs`, `src/StateStore.cs`, `src/NotificationService.cs`, `src/Theme.cs`, `src/TaskbarIdentity.cs`):**
   - Cache JSON trong RAM, bỏ quét `Ndi\params` & cập nhật UI khi ẩn khay, giãn nhịp ping Gateway khi idle.
   - Vá deadlock lúc đóng app (`.ConfigureAwait(false)` + timeout 8s), `OnSessionEnding` khôi phục đồng bộ không spawn PowerShell.
   - Tự bật tối ưu khi phát hiện Game/GearUP Boost & tự tắt sau `45s` (tùy chỉnh `15–300s`) khi cả Game lẫn GearUP dừng.
   - Hỗ trợ `--tray`, Scheduled Task `ONLOGON` `RunLevel=Highest` (`0 UAC`), bấm `X` ẩn khay luôn, Menu tối + 1 chạm tray + `"Tạm tắt giới hạn tải nền"`, chấm trạng thái trên icon Taskbar (`ITaskbarList3::SetOverlayIcon`), thông báo thông minh nhận biết Fullscreen (`Tất cả` / `Chỉ lỗi` / `Tắt`).

---

## 3. Cấu trúc dự án

```text
C:\Wififix\
├── WiFiGameOptimizer.sln                # Solution gồm app chính & bộ test MSTest
├── WiFiGameOptimizer.csproj             # Dự án chính net8.0-windows (x64, v1.2.0)
├── build.ps1                            # Build via .NET 8/10 SDK hoặc fallback Roslyn + .NET 8 Runtime
├── Install-App.ps1                      # Cài vào Downloads\Programs\WiFiGameOptimizer + --exit-graceful + shortcuts
├── Uninstall-App.ps1                    # Gỡ cài đặt, xóa Scheduled Task & shortcuts
├── README.md / STATUS.md
├── assets\
│   ├── app.ico
│   └── app.manifest                     # v1.2.0.0, requireAdministrator, PerMonitorV2
├── tools\
│   ├── Launcher.cs                      # Native launcher v1.2 (thoát sớm ở GUI mode)
│   └── MakeIcon.ps1
├── src\
│   ├── AssemblyInfo.cs                  # Metadata 1.2.0 + InternalsVisibleTo("WiFiGameOptimizer.Tests")
│   ├── Program.cs                       # --tray, --relaunch, --exit-graceful, --check, --ui-check, log rotation
│   ├── MainForm.cs                      # Giao diện 1 màn hình 560×708, vòng đời Auto-On/Off, Settings dialog
│   ├── Theme.cs                         # Dark palette, StyledButton, DarkMenuRenderer, Dark Title Bar
│   ├── TaskbarIdentity.cs               # AppUserModelID, SetOverlayIcon, StartupTaskHelper (ONLOGON Highest)
│   ├── StateStore.cs                    # RAM cache, atomic JSON, di trú v1.0 -> v1.1, ParseGameExecutables
│   ├── OptimizerOrchestrator.cs         # SemaphoreSlim, allowAdapterRestart, batch QoS+Throttle, SetThrottlePaused
│   ├── WifiInfo.cs                      # Adapter, Radio, ProfileName, PingGatewayEx (RTT), WlanNotificationWatcher
│   ├── WifiGameMode.cs                  # WLAN BackgroundScan/MediaStreaming, WifiPowerPlan, PCIe ASPM, EnsureApplied
│   ├── WifiAdapterTuner.cs              # Ndi\params, Disable/Enable-NetAdapterRsc, bảo toàn backup !wrote
│   ├── GameQos.cs                       # ActiveStore DSCP 46/34 cho multi-game + GearUP, NLA backup tách biệt
│   ├── BackgroundThrottle.cs            # Batch WFR_Limit_* (-DSCPAction 8), loại trừ game/GearUP, Metered + BITS
│   ├── WifiChannelAdvisor.cs            # IE 11 QBSS, IE 221 WMM, Band160Group overlap
│   ├── GearUpMonitor.cs                 # IPv4+IPv6 TCP/UDP, error 122 retry, LocalWifiLag, TunnelStallTracker
│   ├── NotificationService.cs           # All/ErrorsOnly/Off, SHQueryUserNotificationState fullscreen, click action
│   └── Verification.cs                  # Bộ kiểm tra offline --check & live read-only --check-live
└── tests\
    ├── run-tests.ps1                    # Tự chọn dotnet test (khi có SDK+NuGet) hoặc offline Roslyn runner
    └── WiFiGameOptimizer.Tests\
        ├── WiFiGameOptimizer.Tests.csproj
        ├── OfflineTestShim.cs           # Shim MSTest tối giản cho máy không có .NET SDK / NuGet
        ├── TestFakes.cs
        ├── StateStoreTests.cs
        ├── WifiGameModeTests.cs
        ├── WifiAdapterTunerTests.cs
        ├── OptimizerOrchestratorTests.cs
        ├── GameQosAndThrottleTests.cs
        ├── GearUpAndChannelTests.cs
        ├── NotificationAndTrayLifecycleTests.cs
        └── AntiPlaceboAndIntegrityTests.cs
```

---

## 4. Build, Cài đặt & Kiểm thử

### Build & Chạy kiểm thử trên máy có .NET 8 Desktop Runtime + VS BuildTools (không cần .NET SDK)
```powershell
.\build.ps1
dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --check
.\tests\run-tests.ps1
```

### Kiểm tra giao diện (`--ui-check`) và kiểm tra live chỉ đọc (`--check-live`)
```powershell
$env:WIFI_OPTIMIZER_DATA = "$env:TEMP\wgo-ui-check"
dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --ui-check
Remove-Item Env:WIFI_OPTIMIZER_DATA -ErrorAction SilentlyContinue
Remove-Item "$env:TEMP\wgo-ui-check" -Recurse -Force -ErrorAction SilentlyContinue

dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --check-live
```

### Trong môi trường có `.NET 8 SDK` + NuGet
```powershell
dotnet build WiFiGameOptimizer.sln -c Release
dotnet test WiFiGameOptimizer.sln -c Release --no-build
```

### Đóng gói Release đa máy (Standalone + Portable + Lite)
```powershell
.\release.ps1 -Version 1.2.0
```
Xuất ra `release\`: `Standalone.exe` (tự chứa .NET 8 Runtime, chạy ngay mọi máy Windows 10/11 x64), `Portable.zip`, `Lite.zip` và `SHA256SUMS.txt`. Đẩy tag `v*` lên GitHub sẽ tự động chạy `.github\workflows\release.yml` để tạo GitHub Release.

### Cài đặt / Gỡ cài đặt (máy dev)
```powershell
.\Install-App.ps1
.\Uninstall-App.ps1
```

---

## Giấy phép (License)

Dự án được phát hành theo giấy phép **MIT** — xem chi tiết tại [LICENSE](LICENSE).
