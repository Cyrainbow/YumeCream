#requires -Version 7.0
[CmdletBinding()]
param([switch]$Offline)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Invoke-WindowsCheck([string]$Name, [scriptblock]$Run) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    Write-Host "Starting $Name"
    try {
        & $Run
        if ($LASTEXITCODE) { throw "Exit code $LASTEXITCODE" }
    } catch { throw "$Name failed. $_" }
    Write-Host "$Name passed in $($timer.Elapsed.TotalSeconds.ToString('F1')) s"
}

Push-Location -LiteralPath $root
try {
    # Only one writer prepares the pinned fonts. Both builds then verify them.
    & ./build/PrepareFonts.ps1 -Offline:$Offline
    # CheckWindows has its own artifacts path. StartDev changes environment
    # variables and populates the package cache used by BundledPlayback.
    $checks = Start-Job -WorkingDirectory $root -ScriptBlock {
        $ErrorActionPreference = 'Stop'
        $timer = [Diagnostics.Stopwatch]::StartNew()
        & ./build/CheckWindows.ps1
        if ($LASTEXITCODE) { throw "CheckWindows exited with $LASTEXITCODE" }
        Write-Host "CheckWindows passed in $($timer.Elapsed.TotalSeconds.ToString('F1')) s"
    }
    try {
        Invoke-WindowsCheck StartDev {
            & ./build/StartDev.ps1 -NoLaunch -InstallGuard:(!$Offline) -Offline:$Offline
        }
        foreach ($name in 'FontRetry', 'LocalCore') {
            Invoke-WindowsCheck $name { dotnet run --project "tests/$name/$name.csproj" -c Release }
        }
        # Build both copies in parallel, but do not run time-sensitive WPF
        # import, playback and handoff checks alongside the compiler.
        Invoke-WindowsCheck BundledPlayback {
            & ./tests/NativeCore/BundledPlayback.ps1 -BeforePlayback {
                try {
                    Receive-Job -Job $checks -Wait -ErrorAction Stop
                    if ($checks.State -ne 'Completed') { throw "Job state $($checks.State)" }
                } catch { throw "CheckWindows failed. $_" }
            }
        }
        if ($checks.State -ne 'Completed' -or $checks.HasMoreData) { throw 'CheckWindows result was not collected.' }
    } finally {
        Remove-Job -Job $checks -Force
    }
} finally { Pop-Location }
