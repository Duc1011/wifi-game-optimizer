param(
    [string]$InstallDir = (Join-Path $env:USERPROFILE 'Downloads\Programs\WiFiGameOptimizer'),
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$buildDir = Join-Path $root 'artifacts\win-x64'
$requiredFiles = @('WiFiGameOptimizer.exe', 'WiFiGameOptimizer.dll', 'WiFiGameOptimizer.runtimeconfig.json')
$missingArtifacts = @($requiredFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $buildDir $_)) })

if (-not $SkipBuild -or $missingArtifacts.Count -gt 0) {
    Write-Host '1/3 Dang build Wi-Fi Game Optimizer v1.1...' -ForegroundColor Cyan
    & (Join-Path $root 'build.ps1') -OutputDirectory $buildDir
} else {
    Write-Host '1/3 Su dung ban build v1.1 san co trong artifacts\win-x64...' -ForegroundColor Cyan
}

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

Write-Host "2/3 Dang cai dat v1.1 vao $InstallDir ..." -ForegroundColor Cyan
$installedDll = Join-Path $InstallDir 'WiFiGameOptimizer.dll'
$exitDll = if (Test-Path -LiteralPath $installedDll) { $installedDll } else { Join-Path $buildDir 'WiFiGameOptimizer.dll' }
if (Test-Path -LiteralPath $exitDll) {
    try { & dotnet.exe $exitDll '--exit-graceful' 2>$null | Out-Null } catch {}
}

$deadline = [DateTime]::UtcNow.AddSeconds(5)
while ([DateTime]::UtcNow -lt $deadline) {
    $running = @(Get-RunningAppProcesses @($InstallDir))
    if ($running.Count -eq 0) { break }
    Start-Sleep -Milliseconds 250
}
if (@(Get-RunningAppProcesses @($InstallDir)).Count -gt 0) {
    throw 'Wi-Fi Game Optimizer dang chay. Hay dong ung dung (hoac chon Thoat & Khoi phuc goc o khay he thong) roi chay lai Install-App.ps1.'
}

New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
foreach ($file in $requiredFiles) {
    Copy-Item -LiteralPath (Join-Path $buildDir $file) -Destination (Join-Path $InstallDir $file) -Force
}
$depsFile = Join-Path $buildDir 'WiFiGameOptimizer.deps.json'
if (Test-Path -LiteralPath $depsFile) {
    Copy-Item -LiteralPath $depsFile -Destination (Join-Path $InstallDir 'WiFiGameOptimizer.deps.json') -Force
}

$installedExe = Join-Path $InstallDir 'WiFiGameOptimizer.exe'
$downloadsProgramsDir = Join-Path $env:USERPROFILE 'Downloads\Programs'
$downloadsProgramsLnk = Join-Path $downloadsProgramsDir 'Wi-Fi Game Optimizer.lnk'
$startMenuLnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Wi-Fi Game Optimizer.lnk'
$desktopLnk = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Wi-Fi Game Optimizer.lnk'

Write-Host '3/3 Dang tao Shortcut Downloads\Programs, Start Menu & Desktop (gan AppUserModelID)...' -ForegroundColor Cyan
$installParent = Split-Path -Parent ([IO.Path]::GetFullPath($InstallDir))
$downloadsFull = [IO.Path]::GetFullPath($downloadsProgramsDir)
$createDownloadsLnk = [string]::Equals($installParent, $downloadsFull, [StringComparison]::OrdinalIgnoreCase)

if ($createDownloadsLnk) {
    & dotnet.exe $installedDll '--create-shortcut' $downloadsProgramsLnk $installedExe
    if ($LASTEXITCODE -ne 0) { throw 'Khong tao duoc Downloads\Programs shortcut.' }
}
& dotnet.exe $installedDll '--create-shortcut' $startMenuLnk $installedExe
if ($LASTEXITCODE -ne 0) { throw 'Khong tao duoc Start Menu shortcut.' }
& dotnet.exe $installedDll '--create-shortcut' $desktopLnk $installedExe
if ($LASTEXITCODE -ne 0) { throw 'Khong tao duoc Desktop shortcut.' }

Write-Host ''
Write-Host 'CAI DAT WI-FI GAME OPTIMIZER v1.1 THANH CONG!' -ForegroundColor Green
Write-Host "Thu muc cai dat : $InstallDir"
if ($createDownloadsLnk) {
    Write-Host "Downloads\Progs : $downloadsProgramsLnk"
}
Write-Host "Desktop shortcut: $desktopLnk"
Write-Host "Start Menu      : $startMenuLnk"
Write-Host ''
Write-Host 'Cach mo & ghim len Taskbar:' -ForegroundColor Yellow
Write-Host '  - Mo nhanh bang shortcut "Wi-Fi Game Optimizer" ngay trong Downloads\Programs (hoac Desktop / Start Menu).'
Write-Host '  - Chuot phai shortcut Wi-Fi Game Optimizer -> Show more options -> Pin to taskbar.'
Write-Host '  - Hoac mo app len, chuot phai icon tren thanh Taskbar -> Pin to taskbar.'
