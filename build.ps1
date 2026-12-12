param([string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$output = if ($OutputDirectory) {
    if ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { [IO.Path]::GetFullPath((Join-Path $root $OutputDirectory)) }
} else { Join-Path $root 'artifacts\win-x64' }
New-Item -ItemType Directory -Path $output -Force | Out-Null

$iconPath = Join-Path $root 'assets\app.ico'
$manifestPath = Join-Path $root 'assets\app.manifest'
if (!(Test-Path -LiteralPath $iconPath)) {
    & (Join-Path $root 'tools\MakeIcon.ps1') -OutputPath $iconPath
}

$dotnet = (Get-Command dotnet.exe).Source
$sdk = & $dotnet --list-sdks | Where-Object { $_ -match '^(8|10)\.' }
if ($sdk) {
    & $dotnet publish (Join-Path $root 'WiFiGameOptimizer.csproj') -c Release -o $output -r win-x64 --self-contained false
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
    Write-Output "Built $output\WiFiGameOptimizer.exe (v1.2 · .NET 8 SDK)"
    return
}

# This fallback uses an installed Visual Studio Roslyn with the existing .NET 8 desktop runtime.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$csc = $null
if (Test-Path -LiteralPath $vswhere) {
    $install = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath 2>$null
    if (![string]::IsNullOrWhiteSpace($install)) {
        $candidate = Join-Path $install 'MSBuild\Current\Bin\Roslyn\csc.exe'
        if (Test-Path -LiteralPath $candidate) { $csc = $candidate }
    }
}
if (!$csc) {
    $csc = @(
        'C:\Program Files (x86)\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe',
        'C:\Program Files\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe'
    ) | ForEach-Object { Get-Item $_ -ErrorAction SilentlyContinue } | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
}
$shared = Join-Path (Split-Path $dotnet) 'shared'
function Find-Runtime($name) {
    Get-ChildItem -Directory (Join-Path $shared $name) |
        Where-Object Name -Like '8.0.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
}
$core = Find-Runtime 'Microsoft.NETCore.App'
$desktop = Find-Runtime 'Microsoft.WindowsDesktop.App'
if (!$core -or !$desktop -or !(Test-Path -LiteralPath $csc)) { throw 'Install the .NET 8 SDK (or .NET 10 SDK) or the .NET 8 desktop runtime and Roslyn.' }
$references = Get-ChildItem $core.FullName,$desktop.FullName -Filter '*.dll' | Group-Object Name | ForEach-Object {
    foreach ($dll in $_.Group) {
        try { [void][Reflection.AssemblyName]::GetAssemblyName($dll.FullName); '/reference:' + $dll.FullName; break } catch [BadImageFormatException] {}
    }
}
$source = (Get-ChildItem (Join-Path $root 'src') -Filter '*.cs').FullName
& $csc /nologo /noconfig /nostdlib+ /langversion:preview /nullable:enable /warnaserror+ /optimize+ /target:winexe /platform:x64 "/win32icon:$iconPath" "/out:$output\WiFiGameOptimizer.dll" $references $source
if ($LASTEXITCODE -ne 0) { throw 'Roslyn build failed.' }
@{ runtimeOptions = @{ tfm = 'net8.0'; framework = @{ name = 'Microsoft.WindowsDesktop.App'; version = '8.0.0' } } } |
    ConvertTo-Json -Depth 5 | Set-Content -Encoding ASCII (Join-Path $output 'WiFiGameOptimizer.runtimeconfig.json')
$legacy = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $legacy /nologo /target:winexe /optimize+ /r:System.Windows.Forms.dll "/win32icon:$iconPath" "/win32manifest:$manifestPath" "/out:$output\WiFiGameOptimizer.exe" (Join-Path $root 'tools\Launcher.cs')
if ($LASTEXITCODE -ne 0) { throw 'Launcher build failed.' }
Write-Output "Built $output\WiFiGameOptimizer.exe (v1.2 · Windows Desktop .NET 8)"
