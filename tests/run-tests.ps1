param(
    [switch]$ForceOffline
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$slnPath = Join-Path $repoRoot 'WiFiGameOptimizer.sln'
$testProjectDir = Join-Path $repoRoot 'tests\WiFiGameOptimizer.Tests'
$dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source

$hasNet8Sdk = $false
try {
    $sdks = & $dotnet --list-sdks 2>$null
    if ($LASTEXITCODE -eq 0 -and ($sdks | Where-Object { $_ -match '^8\.' })) {
        $hasNet8Sdk = $true
    }
} catch {
    $hasNet8Sdk = $false
}

$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$hasNugetPackages = (Test-Path -LiteralPath (Join-Path $nugetRoot 'microsoft.net.test.sdk')) -and
                    (Test-Path -LiteralPath (Join-Path $nugetRoot 'mstest.testframework')) -and
                    (Test-Path -LiteralPath (Join-Path $nugetRoot 'mstest.testadapter'))

if (-not $ForceOffline -and $hasNet8Sdk -and $hasNugetPackages) {
    Write-Host 'Running MSTest suite via .NET 8 SDK (dotnet test WiFiGameOptimizer.sln)...' -ForegroundColor Cyan
    & $dotnet test $slnPath -c Release --nologo
    exit $LASTEXITCODE
}

Write-Host 'Running MSTest suite via offline Roslyn + .NET 8 Desktop Runtime runner...' -ForegroundColor Cyan

$appDll = Join-Path $repoRoot 'artifacts\win-x64\WiFiGameOptimizer.dll'
if (-not (Test-Path -LiteralPath $appDll)) {
    & (Join-Path $repoRoot 'build.ps1')
}
if (-not (Test-Path -LiteralPath $appDll)) {
    throw "Missing build artifact: $appDll"
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$csc = $null
if (Test-Path -LiteralPath $vswhere) {
    $install = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath 2>$null
    if (-not [string]::IsNullOrWhiteSpace($install)) {
        $candidate = Join-Path $install 'MSBuild\Current\Bin\Roslyn\csc.exe'
        if (Test-Path -LiteralPath $candidate) { $csc = $candidate }
    }
}
if (-not $csc) {
    $csc = @(
        'C:\Program Files (x86)\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe',
        'C:\Program Files\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe'
    ) | ForEach-Object { Get-Item $_ -ErrorAction SilentlyContinue } |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
}

$shared = Join-Path (Split-Path $dotnet) 'shared'
function Find-Runtime([string]$name) {
    Get-ChildItem -Directory (Join-Path $shared $name) |
        Where-Object Name -Like '8.0.*' |
        Sort-Object { [version]$_.Name } -Descending |
        Select-Object -First 1
}

$core = Find-Runtime 'Microsoft.NETCore.App'
$desktop = Find-Runtime 'Microsoft.WindowsDesktop.App'
if (-not $core -or -not $desktop -or -not $csc -or -not (Test-Path -LiteralPath $csc)) {
    throw 'Requires either .NET 8 SDK + NuGet packages, or VS Roslyn csc.exe + .NET 8 Desktop Runtime.'
}

$references = Get-ChildItem $core.FullName, $desktop.FullName -Filter '*.dll' | Group-Object Name | ForEach-Object {
    foreach ($dll in $_.Group) {
        try {
            [void][Reflection.AssemblyName]::GetAssemblyName($dll.FullName)
            '/reference:' + $dll.FullName
            break
        } catch [BadImageFormatException] { }
    }
}

$testSources = Get-ChildItem -Path $testProjectDir -Filter '*.cs' -Recurse |
    Where-Object {
        $_.FullName.Substring($testProjectDir.Length) -notmatch '[\\/](bin|obj)[\\/]'
    } |
    Select-Object -ExpandProperty FullName

if (-not $testSources -or $testSources.Count -eq 0) {
    throw "No test source files found in $testProjectDir"
}

$tempOut = Join-Path $env:TEMP ('wgo-tests-bin-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempOut -Force | Out-Null

try {
    $appDllCopy = Join-Path $tempOut 'WiFiGameOptimizer.dll'
    Copy-Item -LiteralPath $appDll -Destination $appDllCopy -Force

    $testDll = Join-Path $tempOut 'WiFiGameOptimizer.Tests.dll'
    & $csc /nologo /noconfig /nostdlib+ /langversion:preview /nullable:enable /warnaserror+ /optimize+ /target:exe /platform:x64 "/reference:$appDllCopy" $references "/out:$testDll" $testSources
    if ($LASTEXITCODE -ne 0) {
        throw 'Offline test compilation failed.'
    }

    @{
        runtimeOptions = @{
            tfm = 'net8.0'
            framework = @{
                name = 'Microsoft.WindowsDesktop.App'
                version = '8.0.0'
            }
        }
    } | ConvertTo-Json -Depth 5 | Set-Content -Encoding ASCII (Join-Path $tempOut 'WiFiGameOptimizer.Tests.runtimeconfig.json')

    & $dotnet $testDll
    $exitCode = $LASTEXITCODE
    exit $exitCode
}
finally {
    if (Test-Path -LiteralPath $tempOut) {
        Remove-Item -LiteralPath $tempOut -Recurse -Force -ErrorAction SilentlyContinue
    }
}
