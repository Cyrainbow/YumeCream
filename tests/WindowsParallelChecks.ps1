#requires -Version 7.0
# Run the real coordinator with short, isolated scripts instead of compiling.
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('yc-checks-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
try {
    $null = New-Item -ItemType Directory -Path "$root/build", "$root/tests/NativeCore"
    Copy-Item -LiteralPath "$PSScriptRoot/../build/WindowsParallel.ps1" -Destination "$root/build"
    'param([switch]$Offline) Set-Content fonts $Offline' | Set-Content "$root/build/PrepareFonts.ps1"
    @'
if (!(Test-Path fonts)) { throw 'Fonts missing' }
Set-Content started $PID
if (Test-Path background) { exit 8 }
if (Test-Path exception) { throw 'Injected failure' }
'@ | Set-Content "$root/build/CheckWindows.ps1"
    @'
param([switch]$NoLaunch,[switch]$InstallGuard,[switch]$Offline)
if (!$NoLaunch -or $Offline -eq $InstallGuard -or (Get-Content fonts) -ne "$Offline") { throw 'Bad arguments' }
for ($i = 0; $i -lt 200 -and !(Test-Path started); $i++) { Start-Sleep -Milliseconds 50 }
if (!(Test-Path started)) { throw 'Worker did not start' }
Set-Content order StartDev
exit 0
'@ | Set-Content "$root/build/StartDev.ps1"
    @'
Add-Content order $args[2]
if ((Test-Path foreground) -and $args[2] -like '*FontRetry*') { exit 9 }
exit 0
'@ | Set-Content "$root/dotnet.ps1"
    function dotnet { & ./dotnet.ps1 @args }
    @'
param([scriptblock]$BeforePlayback)
Add-Content order Prepare
if (!$BeforePlayback) { throw 'Missing barrier' }
& $BeforePlayback
Add-Content order Playback
if (Test-Path runtime) { throw 'Injected runtime failure' }
'@ | Set-Content "$root/tests/NativeCore/BundledPlayback.ps1"
    $order = 'StartDev,tests/FontRetry/FontRetry.csproj,tests/LocalCore/LocalCore.csproj,Prepare,Playback'
    # End with a successful native exit code for the Actions shell.
    foreach ($case in 'background', 'exception', 'foreground', 'runtime', 'offline', 'success') {
        Set-Content -LiteralPath "$root/$case" -Value 1
        $failure = ''
        try { & "$root/build/WindowsParallel.ps1" -Offline:($case -eq 'offline') *> $null }
        catch { $failure = $_.Exception.Message }
        $expected = switch ($case) {
            background { 'CheckWindows failed.*8' }
            exception { 'CheckWindows failed.*Injected failure' }
            foreground { 'FontRetry failed.*9' }
            runtime { 'BundledPlayback failed.*Injected runtime failure' }
            default { '^$' }
        }
        $actual = (Get-Content "$root/order") -join ','
        $wanted = switch ($case) {
            foreground { $order.Split(',')[0..1] -join ',' }
            { $_ -in 'background','exception' } { $order.Split(',')[0..3] -join ',' }
            default { $order }
        }
        if ($failure -notmatch $expected -or $actual -ne $wanted -or (Get-Content "$root/started") -eq "$PID") {
            throw "Unexpected $case result. $failure ($actual)"
        }
        Remove-Item -LiteralPath "$root/$case", "$root/started", "$root/order", "$root/fonts"
        Write-Host "PASS parallel Windows checks ($case)"
    }
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
