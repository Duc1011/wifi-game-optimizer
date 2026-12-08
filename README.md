# Wi-Fi Game Optimizer

Ứng dụng Windows tối giản **1 chạm tối ưu mạng Wi-Fi cho chơi game**, thu nhỏ gọn xuống khay hệ thống và ghim trực tiếp lên thanh Taskbar.

## Cài đặt & Ghim lên Taskbar

1. Chạy `.\Install-App.ps1` trong PowerShell tại `C:\Wififix` để build và cài đặt vào `%USERPROFILE%\Downloads\Programs\WiFiGameOptimizer\` kèm shortcut `Wi-Fi Game Optimizer.lnk` ngay trong `Downloads\Programs`.
2. Bấm mở trực tiếp **Wi-Fi Game Optimizer** trong `Downloads\Programs` (hoặc chuột phải shortcut đó / **Desktop** / **Start Menu** → **Pin to taskbar**; hoặc mở app rồi chuột phải icon trên Taskbar → **Pin to taskbar**).
3. Mỗi lần bấm icon trên Taskbar, app tự yêu cầu quyền Quản trị (UAC) để thao tác đầy đủ.

## Cách sử dụng hằng ngày

1. Mở **Wi-Fi Game Optimizer** → bấm **`BẬT TỐI ƯU WI-FI CHO GAME`**.
2. App tự động thực hiện các mục đã chọn:
   - **Wi-Fi Game Mode:** Tắt quét nền Wi-Fi, bật Media Streaming Mode (`wlanapi.dll`, giữ client handle sống suốt phiên chơi) và chuyển Power Plan Wi-Fi sang Maximum Performance.
   - **Tối ưu Driver Wi-Fi:** Chỉnh thông số tối ưu độ trễ cho card mạng (hỗ trợ Realtek, Intel, MediaTek, Qualcomm; tự bỏ qua nếu đã tối ưu sẵn; tự kiểm tra Gateway và hoàn tác nếu mất mạng).
   - **Ưu tiên gói Game (WMM/DSCP):** Gắn nhãn DSCP 46 (EF / AC_VO) hoặc 34 (AF41 / AC_VI) cho tệp `.exe` của game (`wwm.exe`, tùy chỉnh được).
   - **Giới hạn tải nền:** Giới hạn tạm băng thông các ứng dụng nền (mặc định 3 Mb/s cho `OneDrive.exe, steam.exe, chrome.exe, msedge.exe, qbittorrent.exe`).
3. Bấm **`X`** để thu nhỏ xuống khay hệ thống trong lúc chơi (giữ Game Mode hoạt động). Chơi xong bấm **`ĐANG TỐI ƯU · BẤM ĐỂ TẮT & KHÔI PHỤC`** hoặc chuột phải icon ở khay → **`Thoát & Khôi phục gốc`**.
4. Nếu thấy cảnh báo **kênh DFS**, bấm **`Gợi ý kênh Router`** để xem kênh 5 GHz non-DFS 80 MHz sạch nhất cấu hình trên Router.

## Gỡ cài đặt & Kiểm thử

- Gỡ cài đặt: chạy `.\Uninstall-App.ps1`.
- Build & chạy kiểm thử:
```powershell
.\build.ps1
dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --check
dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --check-live
dotnet .\artifacts\win-x64\WiFiGameOptimizer.dll --ui-check
```
