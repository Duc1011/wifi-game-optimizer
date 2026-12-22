param(
    [string]$Version = '1.2.0',
    [string]$OutputDir = '',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $root 'release'
} elseif (-not [IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = [IO.Path]::GetFullPath((Join-Path $root $OutputDir))
}

$cleanVersion = $Version.TrimStart('v', 'V')
$csproj = Join-Path $root 'WiFiGameOptimizer.csproj'
$dotnet = (Get-Command dotnet.exe).Source

if (-not $SkipTests) {
    Write-Host '1/4 Dang chay bo kiem thu...' -ForegroundColor Cyan
    & (Join-Path $root 'tests\run-tests.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'Bo kiem thu that bai.' }
} else {
    Write-Host '1/4 Bo qua buoc test (-SkipTests).' -ForegroundColor DarkGray
}

if (Test-Path -LiteralPath $OutputDir) {
    Remove-Item -LiteralPath $OutputDir -Recurse -Force
}
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

$stageStandalone = Join-Path $OutputDir '_stage_standalone'
$stagePortable = Join-Path $OutputDir '_stage_portable'
$stageLite = Join-Path $OutputDir '_stage_lite'

$readmeContent = @"
Wi-Fi Game Optimizer v$cleanVersion (Windows 10/11 64-bit)
==========================================================

Tuong thich:
- Moi may Windows 10 / 11 64-bit.
- Da hang card Wi-Fi: Intel, Realtek, MediaTek, Qualcomm/Killer, Broadcom.
- Moi tua game (chon truc tiep tu cua so game dang chay hoac nhap ten .exe).
- Tu dong ho tro them GearUP Booster neu may co cai.

Cach dung:
1. Chay WiFiGameOptimizer.exe (Windows se hoi quyen Administrator/UAC de toi uu mang).
2. Bam nut lon "BAT TOI UU WI-FI CHO GAME".
3. Bam X de thu gon xuong khay he thong khi choi.
4. De ghim len Taskbar: mo app -> chuot phai icon tren Taskbar -> Pin to taskbar.
5. Choi xong bam "DANG TOI UU - BAM DE TAT & KHOI PHUC" (hoac de tu dong tat sau 45s).
6. Muon tra ve mac dinh goc 100%: bam "Khoi phuc tat ca mac dinh".

Luu y:
- Ban Standalone / Portable da goi san .NET 8 Runtime, chay ngay tren moi may khong can cai them gi.
- Ban Lite can may da cai san .NET 8 Desktop Runtime (x64).
- Du lieu & ban sao luu goc nam tai: %LOCALAPPDATA%\WiFiGameOptimizer
- Ma nguon & cap nhat: https://github.com/Duc1011/wifi-game-optimizer/releases
"@

Write-Host "2/4 Dang build ban Standalone single-file (self-contained win-x64) v$cleanVersion..." -ForegroundColor Cyan
& $dotnet publish $csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $stageStandalone
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (Standalone) that bai.' }

$standaloneOut = Join-Path $OutputDir "WiFiGameOptimizer-v$cleanVersion-win-x64-Standalone.exe"
Copy-Item -LiteralPath (Join-Path $stageStandalone 'WiFiGameOptimizer.exe') -Destination $standaloneOut -Force

New-Item -ItemType Directory -Path $stagePortable -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $stageStandalone 'WiFiGameOptimizer.exe') -Destination (Join-Path $stagePortable 'WiFiGameOptimizer.exe') -Force
[IO.File]::WriteAllText((Join-Path $stagePortable 'README.txt'), $readmeContent, [Text.UTF8Encoding]::new($false))
$portableZip = Join-Path $OutputDir "WiFiGameOptimizer-v$cleanVersion-win-x64-Portable.zip"
Compress-Archive -Path (Join-Path $stagePortable '*') -DestinationPath $portableZip -Force

Write-Host "3/4 Dang build ban Lite (framework-dependent win-x64) v$cleanVersion..." -ForegroundColor Cyan
& $dotnet publish $csproj -c Release -r win-x64 --self-contained false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $stageLite
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (Lite) that bai.' }
[IO.File]::WriteAllText((Join-Path $stageLite 'README.txt'), $readmeContent, [Text.UTF8Encoding]::new($false))
$liteZip = Join-Path $OutputDir "WiFiGameOptimizer-v$cleanVersion-win-x64-Lite.zip"
Compress-Archive -Path (Join-Path $stageLite '*') -DestinationPath $liteZip -Force

Write-Host '4/4 Dang tao SHA256SUMS.txt va don thu muc tam...' -ForegroundColor Cyan
$artifacts = @($standaloneOut, $portableZip, $liteZip)
$sumLines = foreach ($file in $artifacts) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($file))"
}
[IO.File]::WriteAllLines((Join-Path $OutputDir 'SHA256SUMS.txt'), $sumLines, [Text.UTF8Encoding]::new($false))

Remove-Item -LiteralPath $stageStandalone, $stagePortable, $stageLite -Recurse -Force

Write-Host ''
Write-Host "HOAN TAT RELEASE v$cleanVersion!" -ForegroundColor Green
Get-ChildItem -LiteralPath $OutputDir | Select-Object Name, @{Name='SizeMB';Expression={[math]::Round($_.Length / 1MB, 2)}} | Format-Table -AutoSize
