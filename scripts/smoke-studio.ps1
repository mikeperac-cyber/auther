param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\src\Auther.App\bin\x64\Debug\net10.0-windows10.0.22621.0\Auther.App.exe'),
    [int]$TimeoutSec = 30
)

# UI smoke check for the 3D Studio window (regression for the WinUI pooled-shadow re-add crash).
# Requires no other Auther.App instance running: launch with --smoke-studio, wait for exit code.
$ErrorActionPreference = 'Stop'
if (Get-Process Auther.App -ErrorAction SilentlyContinue) {
    Write-Host 'Auther.App is already running. Quit it before running the smoke test.'
    exit 2
}
if (-not (Test-Path $Exe)) { Write-Host "App binary not found: $Exe"; exit 2 }

$log = Join-Path $env:LOCALAPPDATA 'Auther\auther-smoke.log'
Remove-Item $log -ErrorAction SilentlyContinue
$p = Start-Process -FilePath (Resolve-Path $Exe) -ArgumentList '--smoke-studio' -PassThru
if (-not $p.WaitForExit($TimeoutSec * 1000)) {
    try { $p.Kill() } catch { }
    Write-Host "FAIL: smoke run timed out after $TimeoutSec s (window open likely crashed or hung)."
    exit 1
}
$text = if (Test-Path $log) { (Get-Content $log -Raw).Trim() } else { '(no auther-smoke.log was written)' }
Write-Host $text
if ($p.ExitCode -eq 0 -and $text -match 'PASS') { Write-Host 'SMOKE PASS'; exit 0 }
Write-Host "SMOKE FAIL (exit $($p.ExitCode))"
exit 1
