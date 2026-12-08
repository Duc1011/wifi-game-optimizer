param(
    [string]$InstallDir = (Join-Path $env:USERPROFILE 'Downloads\Programs\WiFiGameOptimizer')
)

$ErrorActionPreference = 'Stop'
$legacyInstallDir = Join-Path $env:LOCALAPPDATA 'Programs\WiFiGameOptimizer'
$dataDir = Join-Path $env:LOCALAPPDATA 'WiFiGameOptimizer'
$downloadsProgramsLnk = Join-Path $env:USERPROFILE 'Downloads\Programs\Wi-Fi Game Optimizer.lnk'
$startMenuLnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Wi-Fi Game Optimizer.lnk'
$desktopLnk = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Wi-Fi Game Optimizer.lnk'

foreach ($lnk in @($downloadsProgramsLnk, $startMenuLnk, $desktopLnk)) {
    if (Test-Path -LiteralPath $lnk) {
        Remove-Item -LiteralPath $lnk -Force
        Write-Host "Da xoa shortcut: $lnk"
    }
}

foreach ($dir in @($InstallDir, $legacyInstallDir) | Select-Object -Unique) {
    if (Test-Path -LiteralPath $dir) {
        Remove-Item -LiteralPath $dir -Recurse -Force
        Write-Host "Da go thu muc cai dat: $dir" -ForegroundColor Green
    }
}

if (Test-Path -LiteralPath $dataDir) {
    $hasNic = Test-Path -LiteralPath (Join-Path $dataDir 'nic-backup.json')
    $hasQos = Test-Path -LiteralPath (Join-Path $dataDir 'qos-backup.json')
    if ($hasNic -or $hasQos) {
        Write-Host ''
        Write-Host "Luu y: Van con ban sao luu Driver/QoS trong $dataDir." -ForegroundColor Yellow
        Write-Host 'Neu muon tra ve mac dinh Windows truoc khi xoa du lieu, hay chay lai app va bam "Khoi phuc tat ca mac dinh".'
    }
}
