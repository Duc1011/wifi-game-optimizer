# Wi-Fi Game Optimizer — Trạng thái & Kiểm chứng

## Kiến trúc tinh gọn

- Ứng dụng WinForms .NET 8 x64 (zero NuGet, `/nullable:enable /warnaserror+`), loại bỏ toàn bộ module đo đạc/nhật ký `.jsonl` thừa, chỉ giữ đúng lõi tối ưu Wi-Fi an toàn:
  - `StateStore`: lưu cấu hình và bản sao hoàn nguyên JSON tại `%LOCALAPPDATA%\WiFiGameOptimizer` (tự chuyển tiếp `nic-backup.json`/`qos-backup.json` từ `%LOCALAPPDATA%\WiFiFlightRecorder` nếu có).
  - `WifiInfo`: đọc adapter Wi-Fi, băng tần, kênh, DFS, RSSI, Link Speed, chuẩn PHY và ping kiểm tra Gateway.
  - `WifiGameMode`: tắt Background Scan + bật Media Streaming qua persistent WLAN handle + Power Plan Max Perf + tự khôi phục khi thoát/tắt máy/crash.
  - `WifiAdapterTuner`: đọc `Ndi\params`, chỉnh theo `[guid]$_.InterfaceGuid`, kiểm tra Gateway 15s và tự rollback khi lỗi.
  - `GameQos` & `BackgroundThrottle`: quản lý QoS tiền tố `WFR_Game_` (DSCP 46/34) và `WFR_Limit_*` (giới hạn app nền trong phiên).
  - `WifiChannelAdvisor`: quét phổ sóng `WlanGetNetworkBssList` theo yêu cầu để cảnh báo DFS và gợi ý kênh non-DFS 80 MHz sạch nhất.
  - `OptimizerOrchestrator`: điều phối bật/tắt 1 chạm và hoàn nguyên toàn bộ.
  - `TaskbarIdentity`: nhúng `assets\app.ico`, `assets\app.manifest` (`requireAdministrator`, `PerMonitorV2`), gán `AppUserModelID = WiFiGameOptimizer.App` và tạo `.lnk` chuẩn Taskbar.

## Kết quả kiểm thử sau tinh gọn & cài đặt

| Kiểm tra | Kết quả |
|---|---|
| `.\build.ps1` | Thành công `0` lỗi, `0` cảnh báo; nhúng icon `32x32` và manifest `requireAdministrator`. |
| `.\Install-App.ps1` | Cài đặt thành công vào `%LOCALAPPDATA%\Programs\WiFiGameOptimizer\` kèm shortcut Desktop & Start Menu gắn `AppUserModelID`. |
| `--check` (từ bản đã cài) | `Exit=0` — StateStore, WifiGameMode (persistent handle + rollback), Realtek/Intel NIC tuning + Gateway rollback, QoS, BgThrottle, Orchestrator, ChannelAdvisor, tạo `.lnk`, và xác nhận `0` tệp `.jsonl`. |
| `--check-live` (chỉ đọc) | `Exit=0` — `Wi-Fi 6 · 5 GHz · Kênh 108 (DFS) · -43 dBm · 1201 Mb/s`, ping Gateway OK, `Driver props=13, tunable=0` (Realtek RTL8852BE đã ở trạng thái tối ưu). |
| `--ui-check` (từ bản đã cài) | `Exit=0` — Giao diện `560x675`, `AppId HR=0` (`SHGetPropertyStoreForWindow` S_OK), hiển thị đúng icon và đầy đủ thông số Wi-Fi. |
