param(
    [switch]$SkipBuild,
    [switch]$SkipTests,
    [switch]$NoLaunch
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

function Resolve-MSBuild {
    # Prefer whatever Visual Studio instance vswhere reports; fall back to well-known paths.
    $candidates = @()
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        $found = & $vswhere -latest -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' 2>$null | Select-Object -First 1
        if ($found) { $candidates += $found }
    }
    $candidates += @(
        (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe'),
        (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\17\Community\MSBuild\Current\Bin\MSBuild.exe'),
        (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe')
    )
    foreach ($candidate in $candidates) { if ($candidate -and (Test-Path $candidate)) { return $candidate } }
    throw "MSBuild.exe not found. Install Visual Studio with the WinUI 3 workload (or run with -SkipBuild)."
}

$msbuild = Resolve-MSBuild
$releaseDir = Join-Path $repoRoot "src\Auther.App\bin\x64\Release\net10.0-windows10.0.22621.0"
$browserHostDir = Join-Path $repoRoot "src\Auther.BrowserHost\bin\x64\Release\net10.0-windows10.0.22621.0"
$installRoot = Join-Path $env:LOCALAPPDATA "Auther"
$installDir = Join-Path $installRoot "current"
$crashLog = Join-Path $installRoot "auther-crash.log"

if (-not $SkipBuild) {
    Write-Host "[1/5] Building Auther.slnx (Release x64)..." -ForegroundColor Cyan
    & $msbuild (Join-Path $repoRoot "Auther.slnx") /p:Configuration=Release /p:Platform=x64 /m /nologo /v:minimal
    if ($LASTEXITCODE -ne 0) { throw "MSBuild failed with exit code $LASTEXITCODE" }
}

if (-not $SkipTests) {
    Write-Host "[2/5] Running unit & live OCR test suite..." -ForegroundColor Cyan
    dotnet test (Join-Path $repoRoot "tests\Auther.Tests\Auther.Tests.csproj") -p:Platform=x64 -c Release --no-build --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "Tests failed with exit code $LASTEXITCODE" }
}

Write-Host "[3/5] Stopping running Auther instances..." -ForegroundColor Cyan
Get-Process -Name "Auther.App" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800
if (Test-Path $crashLog) { Remove-Item $crashLog -Force }
$traceLog = Join-Path $installRoot "auther-trace.log"
if (Test-Path $traceLog) { Remove-Item $traceLog -Force }

Write-Host "[4/5] Mirroring updated binaries & assets to $installDir..." -ForegroundColor Cyan
New-Item -ItemType Directory -Path $installDir -Force | Out-Null
# robocopy returns 0..7 for success (0=no change, 1=copied, 2=extra deleted, etc.)
& robocopy $releaseDir $installDir /MIR /NFL /NDL /NJH /NJS /NC /NS /NP | Out-Null
if ($LASTEXITCODE -gt 7) { throw "robocopy failed with exit code $LASTEXITCODE" }

# Also include BrowserHost & Chrome extension inside current/
if (Test-Path $browserHostDir) {
    Copy-Item -Path (Join-Path $browserHostDir "Auther.BrowserHost.*") -Destination $installDir -Force
    # Register the Chrome native-messaging host so the unpacked extension can reach the bridge.
    # The extension ID is pinned by the manifest "key" field (see browser-extension/manifest.json).
    $hostExe = Join-Path $installDir "Auther.BrowserHost.exe"
    if (Test-Path $hostExe) {
        & $hostExe --register 2>$null | Out-Null
        Write-Host "Registered Chrome native messaging host com.auther.browser_host." -ForegroundColor DarkGray
    }
}
$extSrc = Join-Path $repoRoot "browser-extension"
if (Test-Path $extSrc) {
    $extDst = Join-Path $installDir "browser-extension"
    New-Item -ItemType Directory -Path $extDst -Force | Out-Null
    Copy-Item -Path (Join-Path $extSrc "*") -Destination $extDst -Recurse -Force
}

Write-Host "[5/5] Updating Start Menu & Desktop shortcuts with embedded icon..." -ForegroundColor Cyan
$exePath = Join-Path $installDir "Auther.App.exe"
$shell = New-Object -ComObject WScript.Shell
$shortcuts = @(
    (Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Auther.lnk"),
    (Join-Path $env:USERPROFILE "Desktop\Auther.lnk")
)
foreach ($lnkPath in $shortcuts) {
    $sc = $shell.CreateShortcut($lnkPath)
    $sc.TargetPath = $exePath
    $sc.WorkingDirectory = $installDir
    $sc.IconLocation = "$exePath,0"
    $sc.Description = "Auther - Native Windows Desktop-Reading AI Companion"
    $sc.Save()
}

$exeItem = Get-Item $exePath
Write-Host "Installed EXE: $($exeItem.FullName) ($($exeItem.Length) bytes, $($exeItem.LastWriteTime))" -ForegroundColor Green

if (-not $NoLaunch) {
    Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class AutherDesktopProbe {
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint dwThreadId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern bool GetUserObjectInformationW(IntPtr hObj, int nIndex, StringBuilder pvInfo, uint nLength, out uint lpnLengthNeeded);
    public static string GetCurrentDesktopName() {
        var h = GetThreadDesktop(GetCurrentThreadId());
        var sb = new StringBuilder(256);
        uint needed;
        GetUserObjectInformationW(h, 2, sb, 512, out needed);
        return sb.ToString();
    }
}
"@ -ErrorAction SilentlyContinue

    $desktopName = [AutherDesktopProbe]::GetCurrentDesktopName()
    $isInteractiveDefaultDesktop = ($desktopName -ieq "Default")

    # Launch detached via Explorer shell on Default desktop, or direct process for smoke check on isolated desktop
    if ($isInteractiveDefaultDesktop) {
        Start-Process -FilePath "explorer.exe" -ArgumentList "`"$exePath`""
    } else {
        Start-Process -FilePath $exePath -WorkingDirectory $installDir | Out-Null
    }
    Start-Sleep -Seconds 4
    $running = @(Get-Process -Name "Auther.App" -ErrorAction SilentlyContinue)
    $primary = $running | Select-Object -First 1
    $hasWindow = $primary -and ($primary.MainWindowHandle -ne [IntPtr]::Zero)
    Write-Host "Live Process (Desktop='$desktopName'): PID=$($primary.Id) Alive=$([bool]$primary) HasVisibleWindow=$hasWindow Title='$($primary.MainWindowTitle)'" -ForegroundColor Green

    # Verify single-instance guard: launching a 2nd copy should wake the 1st and exit immediately
    $second = Start-Process -FilePath $exePath -WorkingDirectory $installDir -PassThru
    Start-Sleep -Seconds 2
    $runningAfter = @(Get-Process -Name "Auther.App" -ErrorAction SilentlyContinue)
    Write-Host "Single-Instance Check: $($runningAfter.Count) Auther.App process(es) active (expected 1)" -ForegroundColor Green

    # If we are running inside an isolated non-Default desktop (e.g. automated build/test sandbox),
    # clean up the smoke-test instance so no invisible process holds the single-instance mutex on Default.
    if (-not $isInteractiveDefaultDesktop) {
        Get-Process -Name "Auther.App" -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Milliseconds 400
        Write-Host "Cleaned up isolated smoke-test instance (ready for interactive launch on Default desktop)." -ForegroundColor Yellow
    }

    if (-not $hasWindow) {
        Write-Host "ERROR: Auther.App started without a visible window!" -ForegroundColor Red
        exit 1
    }
    if (Test-Path $crashLog) {
        Write-Host "CRASH LOG DETECTED:" -ForegroundColor Red
        Get-Content $crashLog
        exit 1
    }
    Write-Host "Zero crash logs. Installation & live smoke check passed!" -ForegroundColor Green
}
