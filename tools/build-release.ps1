<#
.SYNOPSIS
    Builds the AirPlay for Windows installer (Setup.exe).

.DESCRIPTION
    1. Publishes src\WinPlay.App self-contained for win-x64 (users need no .NET) into a clean
       artifacts\publish. Not trimmed (WPF does not support trimming) and not single-file.
    2. Compiles installer\AirPlayForWindows.iss with Inno Setup 6 (ISCC.exe).
    3. Leaves dist\AirPlayForWindows-Setup-<version>.exe plus a fixed-name copy
       dist\AirPlayForWindows-Setup.exe (for a stable "latest" download link), and prints the
       size and SHA256 of both.

    Nothing is installed and the running app is not touched.

.PARAMETER Iscc
    Path to ISCC.exe. By default the usual per-user and per-machine Inno Setup 6 folders are
    searched, then PATH.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\build-release.ps1
#>
[CmdletBinding()]
param(
    [string]$Iscc
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$publish = Join-Path $repo 'artifacts\publish'
$dist = Join-Path $repo 'dist'
$iss = Join-Path $repo 'installer\AirPlayForWindows.iss'

function Find-Iscc {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    )
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw 'ISCC.exe (Inno Setup 6.3 or later) not found. Install it from https://jrsoftware.org/isdl.php or pass -Iscc <path>.'
}
if (-not $Iscc) { $Iscc = Find-Iscc }

# 1. Clean self-contained publish
Write-Host '== Publishing (self-contained, win-x64) ==' -ForegroundColor Cyan
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
& dotnet publish (Join-Path $repo 'src\WinPlay.App\WinPlay.App.csproj') -c Release -p:Platform=x64 `
    -r win-x64 --self-contained true -p:PublishTrimmed=false -p:PublishSingleFile=false -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

$exe = Join-Path $publish 'WinPlay.App.exe'
if (-not (Test-Path $exe)) { throw "publish produced no $exe" }
$files = Get-ChildItem $publish -Recurse -File
$pubMB = ($files | Measure-Object Length -Sum).Sum / 1MB
$version = (Get-Item $exe).VersionInfo.FileVersion
Write-Host ('Published {0} files, {1:N1} MB, WinPlay.App.exe file version {2}' -f $files.Count, $pubMB, $version)

# 2. Installer
Write-Host '== Compiling the installer ==' -ForegroundColor Cyan
New-Item -ItemType Directory -Force $dist | Out-Null
& $Iscc /Q "/DSourceDir=$publish" $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" }

# 3. Versioned + fixed-name copies
$short = ($version -split '\.')[0..2] -join '.'
$setup = Join-Path $dist "AirPlayForWindows-Setup-$short.exe"
if (-not (Test-Path $setup)) { throw "expected $setup was not produced" }
$fixed = Join-Path $dist 'AirPlayForWindows-Setup.exe'
Copy-Item $setup $fixed -Force

Write-Host '== Result ==' -ForegroundColor Cyan
foreach ($f in @($setup, $fixed)) {
    $item = Get-Item $f
    $hash = (Get-FileHash $f -Algorithm SHA256).Hash
    Write-Host ('{0}  {1:N1} MB  ({2:N0} bytes)' -f $item.Name, ($item.Length / 1MB), $item.Length)
    Write-Host ('  SHA256 {0}' -f $hash)
}
