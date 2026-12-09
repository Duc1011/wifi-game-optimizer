# Wi-Fi Game Optimizer `v1.1`

Ứng dụng Windows 10/11 (WinForms .NET 8 / x64, zero NuGet) tối giản **1 màn hình ghim Taskbar — 1 chạm tối ưu mạng Wi-Fi cho chơi game**, tối ưu chuyên sâu cho **Realtek RTL8852BE Wi-Fi 6**, **Where Winds Meet (`wwm.exe`)** và **GearUP Booster** (`gearup_booster.exe` / `gunetfilter`), tuyệt đối **không bloat / không thêm tab đo đạc** và **chống placebo 100%**.

> **Bảo toàn mốc `v1.0`:** Mốc `v1.0` được lưu tại commit `b5f2583` (`git tag -a v1.0 b5f2583`). Bản `v1.1` (`1.1.0`) tương thích ngược hoàn toàn với các tệp cấu hình và sao lưu `v1.0` trong `%LOCALAPPDATA%\WiFiGameOptimizer\`.

---

## 1. Triết lý thiết kế: 1 Màn hình Tối giản & Chống Placebo

- **Giữ nguyên 1 màn hình tối giản (`560×708`):** Không thêm tab biểu đồ, không bảng đo ping/jitter dạng telemetry, không ghi bất kỳ tệp `.jsonl` nào. Cài đặt nâng cao được gom gọn vào nút `⚙` trên Header.
- **Chính sách Anti-Placebo tuyệt đối:**
  - **Không** tự ý đổi DNS hệ thống (`Set-DnsClientServerAddress` / `netsh interface ip set dns`).
  - **Không** ghi `TcpAckFrequency = 1`, `TCPNoDelay`, `NetworkThrottlingIndex`, `SystemResponsiveness` hay các lệnh `netsh int tcp` placebo.
  - **Không** chạm khóa ẩn ngoài `Ndi\params` chuẩn của driver và `NetAdapterRsc` (`Get/Disable/Enable-NetAdapterRsc`).

---

## 2. Tính năng trọng tâm `v1.1`

1. **Wi-Fi Game Mode (`src/WifiGameMode.cs`):**
   - Tắt quét nền Wi-Fi & bật Media Streaming qua `wlanapi.dll` (giữ client handle mở suốt phiên, tự phục hồi handle sau Sleep/Resume hoặc Wi-Fi reconnect via `EnsureApplied`).
   - Đặt Power Plan Wi-Fi = **Max Perf** và tắt **PCIe ASPM (`0/0`)** theo phiên qua `powrprof.dll` (tránh micro-stutter 20–200ms trên RTL8852BE, tự hoàn nguyên khi tắt/thoát/crash).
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

## 3. Bảng đối chiếu 17/17 ý tưởng (`v1.0` → `v1.1`)

| # | Ý tưởng (Nhóm) | Trạng thái ở `v1.1` | Vị trí mã nguồn | Ghi chú kỹ thuật & phạm vi |
| --- | --- | --- | --- | --- |
| **1** | Tắt `PCIe ASPM = Off` theo phiên (G1) | **Đã triển khai** | `src/WifiGameMode.cs` | Dùng `powrprof.dll` (`501a4d13-...` / `ee12f906-...`) tắt `0/0` khi bật phiên, tự hoàn nguyên khi tắt/crash; 0 lần restart card. |
| **2** | Cắt 80–90% tải nền khi ẩn khay (G1) | **Đã triển khai** | `src/StateStore.cs`, `src/MainForm.cs` | Cache JSON theo `(File, Type)` trong RAM; bỏ `RefreshState()` khi ẩn khay; cache `NicTuner.Read`; giãn nhịp ping Gateway 4 nhịp (~14s) khi idle. |
| **3** | Vá deadlock đóng app & tối ưu tắt máy (G1) | **Đã triển khai** | `src/MainForm.cs`, `src/OptimizerOrchestrator.cs`, `src/GameQos.cs`, `src/BackgroundThrottle.cs`, `src/WifiAdapterTuner.cs` | Thêm `.ConfigureAwait(false)` toàn bộ backend; `CleanupTransientSync()` chạy off-context timeout 8s; `OnSessionEnding` chỉ gọi P/Invoke & `netsh` đồng bộ (không PowerShell). |
| **4** | Chặn restart card khi Game/GearUP chạy (G1) | **Đã triển khai** | `src/OptimizerOrchestrator.cs`, `src/MainForm.cs` | `allowAdapterRestart = false` khi `fromAuto` hoặc `GearUP Boosting` hoặc `GameRunning`; bỏ qua cả `NicTuner.Apply` lẫn `WriteRscState`. |
| **5** | Tự phục hồi `WLAN handle` sau Sleep/Reconnect (G1) | **Đã triển khai** | `src/WifiGameMode.cs`, `src/MainForm.cs` | `WifiGameMode.EnsureApplied()` + `PowerModeChanged (Resume)` + `WlanNotificationWatcher`. |
| **6** | Sửa vòng lặp NLA & gộp batch DSCP+Throttle (G1) | **Đã triển khai** | `src/GameQos.cs`, `src/BackgroundThrottle.cs`, `src/OptimizerOrchestrator.cs` | Sửa `IsAlreadyApplied` kiểm tra `"ActiveStore"`; `SyncActiveState()` xóa `qos-backup.json` & giữ `nla-backup.json` không xóa registry; `ApplyCombinedSessionAsync` gộp 1 PowerShell batch. |
| **7** | Tắt Wi-Fi WDI RSC (`Disable-NetAdapterRsc`) (G2) | **Đã triển khai** | `src/WifiAdapterTuner.cs` | Đọc/tắt `IPv4`/`IPv6` RSC lưu vào `nic-backup.json`, hoàn nguyên trong `Restore()`, bỏ qua êm nếu driver không hỗ trợ. |
| **8** | Vá điểm mù Throttle chiều tải xuống (G2) | **Đã triển khai** | `src/BackgroundThrottle.cs` | Gắn `-DSCPAction 8` (`AC_BK`), loại trừ tất cả Game + `gearup_booster.exe`, thêm Wi-Fi Metered `cost=Fixed` + tạm dừng user `BITS` jobs theo phiên. |
| **9** | Phân biệt Wi-Fi nội bộ vs GearUP/ISP + IPv6 + DFS (G2) | **Đã triển khai** | `src/WifiInfo.cs`, `src/GearUpMonitor.cs`, `src/MainForm.cs` | `PingGatewayEx` cảnh báo `LocalWifiLag` (`> 40ms` 2 nhịp); `AF_INET6` TCP/UDP; `TunnelStallTracker` (`GetProcessIoCounters`); `WlanNotificationWatcher`. |
| **10** | Nâng cấp Gợi ý kênh Router (G2) | **Đã triển khai** | `src/WifiChannelAdvisor.cs` | Đọc `IE 11` (QBSS %), `IE 221` (WMM IE), sửa chồng lấn `Band160Group` (`36..64`, `100..128`). |
| **11** | Vòng đời tự động: Auto-On + Auto-Off 45s (G3) | **Đã triển khai** | `src/MainForm.cs`, `src/StateStore.cs` | Tự bật khi Game/GearUP chạy; tự tắt sau `AutoOffDelaySeconds` (mặc định 45s) khi cả 2 dừng (chỉ đếm khi đã thấy Game/Boost trong phiên). |
| **12** | Tự khởi động `--tray` + `ONLOGON` Highest + `X` ẩn khay (G3) | **Đã triển khai** | `src/Program.cs`, `src/TaskbarIdentity.cs`, `src/MainForm.cs` | `--tray` ẩn ngay khi mở (vẫn chạy `OnStartup` qua `CreateHandle`/`BeginInvoke`); Scheduled Task XML `HighestAvailable` 0 UAC; `MinimizeToTrayAlways`. |
| **13** | Tray 1 chạm + Dark Menu + Tạm tắt Throttle + Overlay (G3) | **Đã triển khai** | `src/Theme.cs`, `src/TaskbarIdentity.cs`, `src/MainForm.cs` | Bỏ `ShowFromTray()` khi bấm bật/tắt ở tray; menu `"Tạm tắt giới hạn tải nền"`; `DarkMenuRenderer`; `DWMWA_USE_IMMERSIVE_DARK_MODE`; `ITaskbarList3::SetOverlayIcon`. |
| **14** | Thông báo thông minh cho Fullscreen (G3) | **Đã triển khai** | `src/NotificationService.cs`, `src/MainForm.cs` | 3 chế độ (`All`/`ErrorsOnly`/`Off`); `SHQueryUserNotificationState` + âm báo nhẹ; click `gearup_remind` bật tối ưu; gộp tip đóng cửa sổ qua `NotificationService`. |
| **15** | Multi-game + Cửa sổ đang chạy + `⚙ Cài đặt` + GearUP action (G3) | **Chọn lọc (Có giới hạn)** | `src/MainForm.cs` | **Đưa vào:** Nhiều `.exe`, `"Chọn từ cửa sổ đang chạy"`, gom `⚙` lên Header, nút `"Tối ưu ngay"` trên `gearUpBar`, `ToolTip`, `NumericUpDown`. **Hoãn/Bỏ:** Không thêm tab, không nới chiều cao cửa sổ, không làm profile riêng từng game để giữ giao diện 1 màn hình tối giản. |
| **16** | Đóng gói gọn (`Launcher.cs`, `--exit-graceful`) + 4 edge cases (G4) | **Đã triển khai** | `tools/Launcher.cs`, `WiFiGameOptimizer.csproj`, `build.ps1`, `Install-App.ps1`, `Uninstall-App.ps1`, `src/Program.cs`, `src/GearUpMonitor.cs`, `src/WifiAdapterTuner.cs` | `Launcher.cs` thoát sớm chế độ GUI; thống nhất `net8.0-windows`; retry `ERROR_INSUFFICIENT_BUFFER (122)`; giữ `nic-backup.json` khi `!wrote`; `--relaunch` mutex wait; xoay vòng `error.log` 256 KB. |
| **17** | Chính sách Anti-Placebo bắt buộc (G4) | **Bắt buộc (P0)** | Toàn bộ `src/` & `tests/` | Cấm DNS, `TcpAckFrequency`, `TCPNoDelay`, `NetworkThrottlingIndex`, `SystemResponsiveness`, `netsh int tcp`, và tệp `.jsonl`. |

---

## 4. Cấu trúc dự án

```text
C:\Wififix\
├── WiFiGameOptimizer.sln                # Solution gồm app chính & bộ test MSTest
├── WiFiGameOptimizer.csproj             # Dự án chính net8.0-windows (x64, v1.1.0)
├── build.ps1                            # Build via .NET 8/10 SDK hoặc fallback Roslyn + .NET 8 Runtime
├── Install-App.ps1                      # Cài vào Downloads\Programs\WiFiGameOptimizer + --exit-graceful + shortcuts
├── Uninstall-App.ps1                    # Gỡ cài đặt, xóa Scheduled Task & shortcuts
├── README.md / STATUS.md
├── assets\
│   ├── app.ico
│   └── app.manifest                     # v1.1.0.0, requireAdministrator, PerMonitorV2
├── tools\
│   ├── Launcher.cs                      # Native launcher v1.1 (thoát sớm ở GUI mode)
│   └── MakeIcon.ps1
├── src\
│   ├── AssemblyInfo.cs                  # Metadata 1.1.0 + InternalsVisibleTo("WiFiGameOptimizer.Tests")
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

## 5. Build, Cài đặt & Kiểm thử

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

### Cài đặt / Gỡ cài đặt
```powershell
.\Install-App.ps1
.\Uninstall-App.ps1
```
