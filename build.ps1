# SILENTIVM build script
# Builds SILENTIVM.exe with the C# compiler that ships with .NET Framework 4.x on Windows 10 and 11.
# No Visual Studio, no SDK and no extra packages needed.
#
# Usage: right click build.ps1 and choose "Run with PowerShell", or run:  powershell -ExecutionPolicy Bypass -File .\build.ps1

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) {
    Write-Host "Could not find the .NET Framework 4.x C# compiler (csc.exe)." -ForegroundColor Red
    exit 1
}

$src = Join-Path $root "src\SILENTIVM.cs"
$signals = Join-Path $root "src\RaidSignals.cs"
$icon = Join-Path $root "assets\silentium.ico"
$iconDim = Join-Path $root "assets\silentium_dim.ico"
$outDir = Join-Path $root "dist"
$out = Join-Path $outDir "SILENTIVM.exe"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# Close a running copy first so the exe can be replaced.
$running = Get-Process -Name SILENTIVM -ErrorAction SilentlyContinue
if ($running) {
    if (Test-Path $out) { & $out --exit 2>$null }
    Start-Sleep -Seconds 2
    Get-Process -Name SILENTIVM -ErrorAction SilentlyContinue | Stop-Process -Force
}

& $csc /nologo /optimize+ /target:winexe /platform:anycpu /langversion:5 `
    /win32icon:"$icon" `
    /resource:"$icon",silentium.ico `
    /resource:"$iconDim",silentium_dim.ico `
    /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll `
    /out:"$out" "$src" "$signals"

if ($LASTEXITCODE -ne 0) {
    Write-Host "Build failed." -ForegroundColor Red
    exit 1
}

# Default settings file, only written if one does not exist yet.
$cfg = Join-Path $outDir "config.json"
if (-not (Test-Path $cfg)) {
@'
{
  "logsPath": "",
  "mode": "fadeMute",
  "duckPercent": 15,
  "fadeMs": 1000,
  "targets": [ "chrome" ],
  "processes": [ "chrome", "Spotify", "msedge", "firefox", "brave", "opera" ],
  "enabled": true,
  "startWithWindows": true
}
'@ | Set-Content -Path $cfg -Encoding UTF8
}

Write-Host "Built $out" -ForegroundColor Green
Write-Host "Start it with: $out"
