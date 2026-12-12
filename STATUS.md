# Wi-Fi Game Optimizer — Trạng thái & Kiểm chứng

## v1.2 · Rà soát ngày 12/12/2026

- Đổi nhãn giao diện, metadata và bản Windows sang `1.2.0`. Các bản sao lưu v1.0/v1.1 vẫn đọc được.
- Wi-Fi Game Mode lưu giá trị gốc trước mỗi lần ghi trên từng power plan, kể cả lần ghi của watchdog khi đổi plan. Nếu chỉ ghi được một nửa cặp AC/DC, app thử hoàn tác ngay. Mục hoàn tác lỗi được giữ lại để thử lại lần sau.
- Kiểm trên bản sao repo Windows 11 bằng `build.ps1`, `tests/run-tests.ps1 -ForceOffline` (**43/43**) và `--check` (**62/62**). Ca khởi động dưới khay chạy trong bộ test. Kiểm hiệu lực ASPM khi chạy game và tương tác hai app trên phiên thật còn mở.

## Ghi nhận v1.1

## Bổ sung kiểm chứng khôi phục adapter và tải nền

- Driver Wi-Fi giữ bản sao gốc của adapter trước. Lỗi sau khi ghi một phần được hoàn tác theo các giá trị ngay trước lần thử. Nếu RSC chưa khôi phục được, bản sao giữ phần RSC để thử tiếp.
- Luồng giới hạn tải nền dùng chung bước chụp Metered/BITS trước khi ghi. Lỗi khôi phục giữ bản sao trên đĩa để retry. Windows logoff chỉ dọn những giá trị đã khôi phục thành công.

## 1. Bảo toàn mốc `v1.0` & Định danh `v1.1`

- **Mốc `v1.0`:** Bảo toàn tại commit `b5f2583` (`Update default background throttle list and README`).
- **Định danh `v1.1` (`1.1.0`):** Đồng nhất trên `WiFiGameOptimizer.csproj` (`net8.0-windows`, `<Version>1.1.0</Version>`), `src/AssemblyInfo.cs` (`1.1.0.0`, `InternalsVisibleTo("WiFiGameOptimizer.Tests")`), `assets/app.manifest` (`1.1.0.0`), `tools/Launcher.cs` (`1.1.0.0`), và `Program.AppVersion = "v1.1"` (`MainForm.Text = "Wi-Fi Game Optimizer v1.1"`).
- **Tương thích nâng cấp:** `StateStore.LoadSettings()` tự động di trú các cờ `v1.0` (`EnableNotifications`, `MinimizeToTrayWhenActive`) sang `v1.1` mà không ghi đè hoặc mất dữ liệu sao lưu cũ.

---

## 2. Bảng ánh xạ 17/17 ý tưởng (`v1.0` → `v1.1`)

| # | Ý tưởng | Trạng thái | Tệp nguồn | Kiểm chứng |
|---|---|---|---|---|
| 1 | Session `PCIe ASPM = Off` | **Đã triển khai** | `src/WifiGameMode.cs` | `WifiGameModeTests`, `--check` |
| 2 | Cắt 80–90% tải nền khi ẩn khay | **Đã triển khai** | `src/StateStore.cs`, `src/MainForm.cs` | `StateStoreTests` |
| 3 | Vá deadlock đóng app & tối ưu tắt máy | **Đã triển khai** | `src/MainForm.cs`, `src/OptimizerOrchestrator.cs`, backends | `.ConfigureAwait(false)` + timeout 8s + `OnSessionEnding` sync |
| 4 | Chặn restart NIC khi Game/GearUP chạy | **Đã triển khai** | `src/OptimizerOrchestrator.cs`, `src/MainForm.cs` | `OptimizerOrchestratorTests`, `--check` (`WriteCount=0`, `RscWriteCount=0`) |
| 5 | Tự phục hồi `WLAN handle` sau Sleep/Reconnect | **Đã triển khai** | `src/WifiGameMode.cs`, `src/MainForm.cs` | `WifiGameModeTests` (`EnsureApplied`), `--check` |
| 6 | Sửa vòng lặp NLA & batch DSCP+Throttle | **Đã triển khai** | `src/GameQos.cs`, `src/BackgroundThrottle.cs`, `src/OptimizerOrchestrator.cs` | `GameQosAndThrottleTests`, `OptimizerOrchestratorTests`, `--check` |
| 7 | Tắt Wi-Fi WDI RSC (`Disable-NetAdapterRsc`) | **Đã triển khai** | `src/WifiAdapterTuner.cs` | `WifiAdapterTunerTests`, `--check` |
| 8 | Vá điểm mù Throttle (`-DSCPAction 8`, Metered+BITS, auto-exclude) | **Đã triển khai** | `src/BackgroundThrottle.cs` | `GameQosAndThrottleTests`, `--check` |
| 9 | Phân biệt Wi-Fi nội bộ lag vs GearUP/ISP + IPv6 + DFS watcher | **Đã triển khai** | `src/WifiInfo.cs`, `src/GearUpMonitor.cs`, `src/MainForm.cs` | `GearUpAndChannelTests`, `--check` |
| 10 | Gợi ý kênh Router (IE 11 QBSS, IE 221 WMM, 160 MHz) | **Đã triển khai** | `src/WifiChannelAdvisor.cs` | `GearUpAndChannelTests`, `--check` |
| 11 | Tự động trọn vòng đời (Auto-On + Auto-Off 45s) | **Đã triển khai** | `src/MainForm.cs`, `src/StateStore.cs` | `MainForm` + `StateStoreTests` |
| 12 | Khởi động cùng Windows `--tray` + `ONLOGON` Highest + `X` ẩn khay | **Đã triển khai** | `src/Program.cs`, `src/TaskbarIdentity.cs`, `src/MainForm.cs` | `NotificationAndTrayLifecycleTests` (`--tray` STA test) |
| 13 | Tray 1 chạm + Dark Menu + Tạm tắt Throttle + Overlay Icon | **Đã triển khai** | `src/Theme.cs`, `src/TaskbarIdentity.cs`, `src/MainForm.cs` | `OptimizerOrchestratorTests` (`SetThrottlePaused`), `--ui-check` |
| 14 | Thông báo thông minh cho Fullscreen (`All`/`ErrorsOnly`/`Off`) | **Đã triển khai** | `src/NotificationService.cs`, `src/MainForm.cs` | `NotificationAndTrayLifecycleTests`, `--check` |
| 15 | Multi-game + Cửa sổ đang chạy + Header `⚙` + GearUP action | **Chọn lọc (Có giới hạn)** | `src/MainForm.cs` | Giữ đúng `560×708` 1 màn hình; bỏ qua tab phụ & profile riêng |
| 16 | Đóng gói gọn (`Launcher.cs`, `--exit-graceful`) + 4 edge cases | **Đã triển khai** | `tools/Launcher.cs`, `Install/Uninstall-App.ps1`, `src/Program.cs`, `src/GearUpMonitor.cs`, `src/WifiAdapterTuner.cs` | `WifiAdapterTunerTests` (`!wrote`), `AntiPlaceboAndIntegrityTests` |
| 17 | Chính sách Anti-Placebo bắt buộc | **Bắt buộc** | Toàn bộ `src/` & `tests/` | `AntiPlaceboAndIntegrityTests`, `--check` |

---

## 3. Đảm bảo thiết kế & Chống Placebo

- **Anti-placebo:** Quét tĩnh mã nguồn `src/*.cs` xác nhận **0** xuất hiện của `TcpAckFrequency`, `TCPNoDelay`, `NetworkThrottlingIndex`, `SystemResponsiveness`, thay đổi DNS, `netsh int tcp`, và **0** tệp nhật ký `.jsonl`.
- **Giao diện 1 màn hình tối giản:** `--ui-check` xác nhận cửa sổ `560×708` hiển thị gọn đủ thông số, không thêm tab đo đạc, `AppUserModelID` `SHGetPropertyStoreForWindow` trả về `HR=0`.
- **An toàn hoàn nguyên:** Mọi thay đổi theo phiên (`PCIe ASPM`, `WLAN handle`, `WFR_Limit_*`, `Metered + BITS`) đều lưu backup và hoàn nguyên khi tắt tối ưu, thoát ứng dụng hoặc khởi động lại sau sự cố.

---

## 4. Kết quả kiểm thử đã chạy

*(Ghi chú môi trường host: máy hiện tại cài `.NET 8.0.34` Desktop Runtime + VS2022 BuildTools Roslyn `csc.exe`, chưa cài `.NET 8 SDK` (`dotnet --list-sdks` rỗng) nên `dotnet build` / `dotnet test` trực tiếp chưa chạy được trên host này; giải pháp `WiFiGameOptimizer.sln` + `tests\WiFiGameOptimizer.Tests\WiFiGameOptimizer.Tests.csproj` đã cấu hình chuẩn cho `.NET 8 SDK`, còn `.\build.ps1` và `.\tests\run-tests.ps1` biên dịch & chạy kiểm thử đầy đủ qua Roslyn `/nullable:enable /warnaserror+` trên `.NET 8.0.34` Desktop Runtime.)*

| Lệnh kiểm tra | Kết quả | Chi tiết |
| --- | --- | --- |
| `.\build.ps1` | **PASS (`0` lỗi, `0` cảnh báo)** | Build `artifacts\win-x64\WiFiGameOptimizer.dll` + `WiFiGameOptimizer.exe` (`v1.1 · Windows Desktop .NET 8`) |
| `dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --check` | **PASS (`ExitCode=0`, 62/62 assertions)** | Kiểm chứng offline StateStore cache & migration, WifiGameMode + ASPM + EnsureApplied, NIC Tuner + RSC + `!wrote` preservation, Orchestrator (`allowAdapterRestart=false`, `SetThrottlePaused`, batch partial failure), SyncActiveState NLA, GearUpMonitor (`LocalWifiLag`, `TunnelStallTracker`), ChannelAdvisor (QBSS/WMM/160MHz), NotificationService, Anti-placebo, `.jsonl=0`, `.lnk` AppId |
| `.\tests\run-tests.ps1` | **PASS (`ExitCode=0`, 27/27 tests)** | Chạy toàn bộ 8 nhóm test MSTest (`StateStoreTests`, `WifiGameModeTests`, `WifiAdapterTunerTests`, `OptimizerOrchestratorTests`, `GameQosAndThrottleTests`, `GearUpAndChannelTests`, `NotificationAndTrayLifecycleTests` gồm `--tray` `MainForm` STA lifecycle, `AntiPlaceboAndIntegrityTests`) |
| `dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --ui-check` | **PASS (`ExitCode=0`)** | `Single-screen UI rendered (560x708), AppId HR=0, Wi-Fi='Wi-Fi · — · Kênh — · — · 1201 Mb/s', GearUP='● GearUP: Chưa mở'`, `main.png` (`29666` bytes) |
