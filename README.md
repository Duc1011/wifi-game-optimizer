# Wi-Fi Game Optimizer

Ứng dụng Windows 10/11 (WinForms .NET 8 / x64) tối giản **1 chạm tối ưu mạng Wi-Fi cho chơi game**, tích hợp **giám sát GearUP Booster thời gian thực**, **thông báo 2 lớp**, thu nhỏ gọn xuống khay hệ thống và ghim trực tiếp lên thanh Taskbar.

---

## 1. Trong project này có gì?

### Tính năng chính
- **Tối ưu 1 chạm (`BẬT TỐI ƯU WI-FI CHO GAME`):** Bật đồng thời 4 lớp tối ưu Wi-Fi cho phiên chơi game và thu gọn xuống khay hệ thống khi bấm `X`.
  1. **Wi-Fi Game Mode:** Gọi `wlanapi.dll` tắt quét nền Wi-Fi & bật Media Streaming Mode *(giữ client handle mở suốt phiên để Windows `wlansvc` không tự hoàn nguyên)*, đồng thời đặt Power Plan mục Wi-Fi sang **Maximum Performance**.
  2. **Tối ưu Driver Wi-Fi:** Đọc thuộc tính `Ndi\params` của card mạng (hỗ trợ Realtek, Intel, MediaTek, Qualcomm), tự bỏ qua nếu đã tối ưu sẵn, chỉ chỉnh các mục cần thiết và kiểm tra Ping Gateway trong 15 giây (tự động hoàn tác nếu mất kết nối).
  3. **Ưu tiên gói Game (WMM/DSCP):** Gắn nhãn DSCP `46` (EF / AC_VO) hoặc `34` (AF41 / AC_VI) qua `-PolicyStore ActiveStore` (hoạt động mượt trên cả **Windows 11 Home** lẫn Pro), hỗ trợ gắn song song cho tệp `.exe` của game và `gearup_booster.exe`.
  4. **Giới hạn tải nền theo phiên:** Giới hạn tạm băng thông các app nền hay ăn mạng (`opera.exe`, `chrome.exe`, `msedge.exe`, `OneDrive.exe`, `wpscloudsvr.exe`, `steam.exe`, `Zalo.exe`, mặc định `3 Mb/s`) trong `ActiveStore`, tự gỡ khi tắt tối ưu.
- **Giám sát GearUP Booster & Tự động tối ưu:**
  - Tự phát hiện 4 trạng thái: `Chưa mở`, `Đã mở · Chưa Boost`, `Đang Boost ổn định`, và `Lỗi / Mất kết nối` (kiểm tra tiến trình `gearup_booster`, driver `gunetfilter`, bảng kết nối TCP/UDP relay và Gateway; có chống báo nhầm 2 nhịp).
  - Tùy chọn tự động bật tối ưu Wi-Fi ngay khi GearUP bắt đầu Boost (`AutoOptimizeOnGearUp`).
- **Thông báo 2 lớp & Icon khay đổi màu:**
  - Icon khay hệ thống tự đổi chấm màu theo trạng thái (chờ / Xanh lá đang tối ưu / Đỏ khi có lỗi mạng hoặc GearUP).
  - Thông báo góc màn hình Windows (chống spam theo cooldown) khi tối ưu xong, khi GearUP Boost / rớt kết nối / tắt đột ngột, hoặc khi Wi-Fi rớt khỏi Router.
- **Gợi ý kênh Router:** Quét AP xung quanh (thụ động hoặc chủ động 3,5s), cảnh báo nếu đang dùng **kênh DFS**, và gợi ý kênh 5 GHz **non-DFS 80 MHz** sạch nhất (`36–48` hoặc `149–161`).
- **Hoàn tác an toàn 100%:** Lưu bản sao lưu trước khi chỉnh trong `%LOCALAPPDATA%\WiFiGameOptimizer` để **Khôi phục tất cả mặc định** bất cứ lúc nào, kèm tự động khôi phục các trạng thái tạm nếu ứng dụng bị tắt đột ngột.

---

## 2. Cấu trúc thư mục & Thành phần tệp

```text
C:\Wififix\
├── WiFiGameOptimizer.csproj   # Cấu hình dự án .NET Desktop x64 (chỉ định app.ico, app.manifest)
├── build.ps1                  # Script build (hỗ trợ .NET 10 SDK hoặc fallback .NET 8 Runtime + VS Roslyn csc.exe)
├── Install-App.ps1            # Build & cài vào Downloads\Programs\WiFiGameOptimizer kèm shortcut ghim Taskbar
├── Uninstall-App.ps1          # Gỡ cài đặt và toàn bộ shortcut (giữ nguyên thư mục backup nếu cần khôi phục)
├── .gitignore                 # Bỏ qua artifacts/, bin/, obj/, .build/, *.user
├── README.md                  # Tài liệu tổng quan kiến trúc & hướng dẫn sử dụng
├── STATUS.md                  # Trạng thái kiểm thử & cấu trúc tổng thể của repo
├── assets\
│   ├── app.ico                # Icon đa độ phân giải của Wi-Fi Game Optimizer
│   └── app.manifest           # Manifest yêu cầu quyền Quản trị (requireAdministrator) & DPI PerMonitorV2
├── tools\
│   ├── Launcher.cs            # Native .NET Framework launcher gọi dotnet.exe WiFiGameOptimizer.dll
│   └── MakeIcon.ps1           # Script tạo assets\app.ico bằng System.Drawing
└── src\
    ├── Program.cs             # Entry point, single-instance Mutex + EventWaitHandle đánh thức cửa sổ khay, CLI flags
    ├── MainForm.cs            # Giao diện 1 màn hình (560x708), sự kiện, Timer giám sát nền 3,5s & hộp thoại cài đặt
    ├── Theme.cs               # Bảng màu Dark UI, StyledButton tự giữ màu khi bật/tắt Enabled, DataGridView
    ├── TaskbarIdentity.cs     # Gán AppUserModelID ("WiFiGameOptimizer.App") cho Process, HWND & tạo .lnk ghim Taskbar
    ├── StateStore.cs          # Lưu/đọc cấu hình & bản sao lưu JSON nguyên tử tại %LOCALAPPDATA%\WiFiGameOptimizer
    ├── OptimizerOrchestrator.cs # Điều phối EnableAll / DisableSession / RestoreAllDefaults / RecoverCrashBackups
    ├── WifiInfo.cs            # Đọc trạng thái adapter Wi-Fi, PHY, băng tần, kênh, RSSI, tốc độ & Ping Gateway (ICMP)
    ├── WifiGameMode.cs        # Bật/tắt Wi-Fi Background Scan, Media Streaming (giữ session handle) & Power Plan Wi-Fi
    ├── WifiAdapterTuner.cs    # Đọc/ghi Ndi\params card Wi-Fi (Realtek/Intel/MediaTek/Qualcomm) & hoàn tác nếu mất mạng
    ├── GameQos.cs             # Quản lý NetQosPolicy DSCP 46/34 (-PolicyStore ActiveStore) cho game & GearUP + NLA registry
    ├── BackgroundThrottle.cs  # Tạo/gỡ theo batch quy tắc giới hạn băng thông app nền (-PolicyStore ActiveStore)
    ├── WifiChannelAdvisor.cs  # Đọc WlanGetNetworkBssList, phân tích IE độ rộng kênh & chấm điểm nhiễu kênh 2,4/5 GHz
    ├── GearUpMonitor.cs       # Probe tiến trình GearUP, driver gunetfilter, bảng TCP/UDP (iphlpapi.dll) & state machine
    ├── NotificationService.cs # Vẽ icon chấm màu trạng thái khay hệ thống & phát BalloonTip chống spam theo cooldown
    └── Verification.cs        # Bộ test tự động --check (offline với fake backends) và --check-live (chỉ đọc trên Windows)
```

---

## 3. Cấu tạo & Kiến trúc hoạt động

### Sơ đồ luồng 3 lớp

```mermaid
flowchart TD
    UI["Lớp Giao diện & Khay hệ thống (MainForm, Theme, NotificationService, TaskbarIdentity)"]
    CORE["Lớp Điều phối & Giám sát (OptimizerOrchestrator, GearUpMonitor, StateStore)"]
    WIN["Lớp Tương tác Windows chuẩn"]

    UI --> CORE
    CORE --> WIN

    WIN --> WLAN["wlanapi.dll & powrprof.dll (Game Mode, BSS Channels, Power Plan)"]
    WIN --> NIC["Registry Ndi\params & Set-NetAdapterAdvancedProperty (Driver Wi-Fi)"]
    WIN --> QOS["NetQos -PolicyStore ActiveStore & Tcpip\QoS (DSCP Game/GearUP, Throttle nền)"]
    WIN --> PROBE["iphlpapi.dll & advapi32.dll (Đọc socket TCP/UDP, Ping Gateway, driver gunetfilter)"]
```

### Tác động lên hệ thống (Minh bạch hoàn toàn)

| Thành phần | Phạm vi tác động | Cách hoàn tác |
| --- | --- | --- |
| **Wi-Fi Game Mode** | Tạm thời trong phiên chạy (tắt quét nền & bật Media Streaming trong RAM qua `wlanapi.dll`, Power Wi-Fi = Max Perf) | Tự trả nguyên bản khi bấm Tắt tối ưu, đóng app, hoặc khởi động lại Windows |
| **Giới hạn tải nền** | Tạm thời trong phiên (`New-NetQosPolicy -PolicyStore ActiveStore`, giới hạn `1–100 Mb/s` trên các `.exe` nền đã chọn) | Tự gỡ khi tắt phiên hoặc khởi động lại Windows |
| **Ưu tiên DSCP / QoS** | `ActiveStore` cho `<game>.exe` + `gearup_booster.exe` và khóa `HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\QoS\Do not use NLA = 1` | Tự xóa khi khởi động lại (`SyncActiveState`), hoặc gỡ sạch qua `Khôi phục tất cả mặc định` |
| **Driver Wi-Fi nâng cao** | Chỉnh trực tiếp cài đặt nâng cao của card Wi-Fi (tương đương *Device Manager → Advanced*), ví dụ Realtek RTL8852BE: `LpsEn=Low`, `MCCSup=Disabled`, `RegRoamLevel=Lowest`, `PreferBand=5G first` | Lưu toàn bộ giá trị cũ vào `nic-backup.json`; hoàn nguyên 1 chạm qua `Khôi phục tất cả mặc định` |
| **Sóng Wi-Fi, Kênh & GearUP** | **Chỉ đọc** (`WlanQueryInterface`, `WlanGetNetworkBssList`, `GetExtendedTcpTable`, `GetExtendedUdpTable`, `OpenServiceW`) | Không chỉnh sửa gì lên Router hay tệp của GearUP |

- **Thư mục lưu dữ liệu & sao lưu:** `%LOCALAPPDATA%\WiFiGameOptimizer\` (`settings.json`, `nic-backup.json`, `qos-backup.json`, `wifi-gamemode.json`, `throttle-backup.json`). Ứng dụng **không** ghi log nhật ký `.jsonl`.
- **Single-instance:** Sử dụng Mutex `Local\WiFiGameOptimizer_Mutex` và sự kiện `Local\WiFiGameOptimizer_Wake`; nếu app đang thu nhỏ ở khay hệ thống mà bạn bấm icon ngoài Taskbar lần nữa, cửa sổ cũ sẽ tự bật lên lại.

---

## 4. Yêu cầu, Cài đặt & Sử dụng

### Yêu cầu
- **Chạy ứng dụng:** Windows 10 / 11 (64-bit) đã cài **.NET 8 Desktop Runtime (`Microsoft.WindowsDesktop.App 8.0.x`)**.
- **Build từ mã nguồn:** Có sẵn .NET 10 SDK **hoặc** Visual Studio / Build Tools với Roslyn (`csc.exe`) + .NET 8 Desktop Runtime.

### Build & Cài đặt 1 lệnh
Tại PowerShell trong thư mục `C:\Wififix`:

```powershell
.\Install-App.ps1
```

Script sẽ build ra `artifacts\win-x64\` (gồm 3 tệp đi kèm bắt buộc: `WiFiGameOptimizer.exe`, `WiFiGameOptimizer.dll`, `WiFiGameOptimizer.runtimeconfig.json`), cài vào `%USERPROFILE%\Downloads\Programs\WiFiGameOptimizer\` và tạo shortcut có sẵn `AppUserModelID` tại:
- `Downloads\Programs\Wi-Fi Game Optimizer.lnk`
- Desktop & Start Menu

**Cách ghim lên thanh Taskbar:** Chuột phải shortcut **Wi-Fi Game Optimizer** → **Show more options** → **Pin to taskbar** *(hoặc mở app rồi chuột phải icon trên Taskbar → Pin to taskbar)*.

### Quy trình sử dụng chuẩn cùng GearUP Booster
1. Mở **Wi-Fi Game Optimizer** → bấm **`BẬT TỐI ƯU WI-FI CHO GAME`** → bấm **`X`** thu gọn xuống khay hệ thống *(hoặc để app tự bật khi GearUP vào trạng thái Boost)*.
2. Mở **GearUP Booster** → bấm **Boost** game → mở game và chơi.
3. Chơi xong: tắt game → **Stop Boost** trong GearUP → chuột phải icon **Wi-Fi Game Optimizer** ở khay hệ thống chọn **`Tắt tối ưu & Khôi phục`** *(hoặc **`Thoát & Khôi phục gốc`**)*.

> Lưu ý: Không thêm các tệp `.exe` của GearUP vào danh sách `Giới hạn tải nền`. Nếu Wi-Fi báo đang ở kênh **DFS**, hãy dùng nút **`Gợi ý kênh Router`** để chọn kênh 5 GHz non-DFS (`36–48` hoặc `149–161`) cấu hình trong trang quản trị Router.

---

## 5. Gỡ cài đặt & Kiểm thử dành cho lập trình viên

- **Gỡ cài đặt:** chạy `.\Uninstall-App.ps1` (gỡ thư mục cài đặt và toàn bộ shortcut).
- **Build & chạy bộ kiểm thử:**

```powershell
.\build.ps1
dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --check       # 34 unit tests (offline với mock backends)
dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --check-live  # Kiểm tra chỉ đọc trên Wi-Fi, Driver & GearUP thật
dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --ui-check    # Render kiểm tra UI, AppUserModelID và chụp main.png
```
