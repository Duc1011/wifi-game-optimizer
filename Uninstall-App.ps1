param(
    [string]$InstallDir = (Join-Path $env:USERPROFILE 'Downloads\Programs\WiFiGameOptimizer')
)

$ErrorActionPreference = 'Stop'
$legacyInstallDir = Join-Path $env:LOCALAPPDATA 'Programs\WiFiGameOptimizer'
$dataDir = Join-Path $env:LOCALAPPDATA 'WiFiGameOptimizer'
$downloadsProgramsLnk = Join-Path $env:USERPROFILE 'Downloads\Programs\Wi-Fi Game Optimizer.lnk'
$startMenuLnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Wi-Fi Game Optimizer.lnk'
$desktopLnk = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Wi-Fi Game Optimizer.lnk'

function Get-RunningAppProcesses([string[]]$targetDirs) {
    $procs = @()
    $procs += @(Get-Process -Name 'WiFiGameOptimizer' -ErrorAction SilentlyContinue)
    $dotnetProcs = Get-CimInstance Win32_Process -Filter "Name = 'dotnet.exe'" -ErrorAction SilentlyContinue
    foreach ($p in $dotnetProcs) {
        if ([string]::IsNullOrWhiteSpace($p.CommandLine)) { continue }
        foreach ($dir in $targetDirs) {
            $dllPath = Join-Path $dir 'WiFiGameOptimizer.dll'
            if ($p.CommandLine.IndexOf($dllPath, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $procs += $p
                break
            }
        }
    }
    return $procs
}

Write-Host 'Dang go cai dat Wi-Fi Game Optimizer v1.1...' -ForegroundColor Cyan
$targetDirs = @($InstallDir, $legacyInstallDir) | Select-Object -Unique
foreach ($dir in $targetDirs) {
    $dll = Join-Path $dir 'WiFiGameOptimizer.dll'
    if (Test-Path -LiteralPath $dll) {
        try { & dotnet.exe $dll '--exit-graceful' 2>$null | Out-Null } catch {}
        break
    }
}

$deadline = [DateTime]::UtcNow.AddSeconds(5)
while ([DateTime]::UtcNow -lt $deadline) {
    $running = @(Get-RunningAppProcesses $targetDirs)
    if ($running.Count -eq 0) { break }
    Start-Sleep -Milliseconds 250
}
if (@(Get-RunningAppProcesses $targetDirs).Count -gt 0) {
    throw 'Wi-Fi Game Optimizer dang chay. Hay dong ung dung (hoac chon Thoat & Khoi phuc goc o khay he thong) roi chay lai Uninstall-App.ps1.'
}

& schtasks.exe /Query /TN 'WiFiGameOptimizer_Autostart' 2>$null | Out-Null
if ($LASTEXITCODE -eq 0) {
    & schtasks.exe /Delete /TN 'WiFiGameOptimizer_Autostart' /F | Out-Null
    if ($LASTEXITCODE -eq 0) {
        Write-Host 'Da xoa tac vu tu khoi dong: WiFiGameOptimizer_Autostart'
    }
}

foreach ($lnk in @($downloadsProgramsLnk, $startMenuLnk, $desktopLnk)) {
    if (Test-Path -LiteralPath $lnk) {
        Remove-Item -LiteralPath $lnk -Force
        Write-Host "Da xoa shortcut: $lnk"
    }
}

foreach ($dir in $targetDirs) {
    if (Test-Path -LiteralPath $dir) {
        Remove-Item -LiteralPath $dir -Recurse -Force
        Write-Host "Da go thu muc cai dat: $dir" -ForegroundColor Green
    }
}

if (Test-Path -LiteralPath $dataDir) {
    $hasNic = Test-Path -LiteralPath (Join-Path $dataDir 'nic-backup.json')
    $hasQos = Test-Path -LiteralPath (Join-Path $dataDir 'qos-backup.json')
    $hasThrottle = Test-Path -LiteralPath (Join-Path $dataDir 'throttle-backup.json')
    if ($hasNic -or $hasQos -or $hasThrottle) {
        Write-Host ''
        Write-Host "Luu y: Van con ban sao luu Driver/QoS/Throttle trong $dataDir." -ForegroundColor Yellow
        Write-Host 'Neu muon tra ve mac dinh Windows truoc khi xoa du lieu, hay chay lai app va bam "Khoi phuc tat ca mac dinh".'
    }
}
