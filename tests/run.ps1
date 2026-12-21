# Runs the log-signal checks with the .NET Framework C# compiler.
# Usage: powershell -ExecutionPolicy Bypass -File .\tests\run.ps1

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) {
    Write-Host "Could not find the .NET Framework 4.x C# compiler (csc.exe)." -ForegroundColor Red
    exit 1
}

$outDir = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$out = Join-Path $outDir "RaidSignalsTests.exe"

& $csc /nologo /optimize- /target:exe /platform:anycpu /langversion:5 `
    /out:"$out" `
    (Join-Path $root "src\RaidSignals.cs") `
    (Join-Path $root "tests\RaidSignalsTests.cs")

if ($LASTEXITCODE -ne 0) {
    Write-Host "Test build failed." -ForegroundColor Red
    exit 1
}

& $out
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Log signal checks passed." -ForegroundColor Green
