#requires -Version 7.0
# Run the real NSIS lifecycle exclusively on a disposable GitHub-hosted VM.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDir,
    [string]$CoreDir = (Join-Path $PSScriptRoot '../../artifacts/local-core')
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:HOSTED_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -notin 'workflow_dispatch','push' -or $env:GITHUB_REF -ne 'refs/heads/main' -or
    $env:GITHUB_REPOSITORY -ne 'Cyrainbow/YumeCream' -or !$IsWindows -or ![Environment]::Is64BitProcess) {
    throw 'This test only runs on the temporary Windows release runner.'
}
$base = [Environment]::GetFolderPath('LocalApplicationData')
$folder = Join-Path $base 'Programs' 'YumeCream'
$data = Join-Path $base 'YumeCream'
$registry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AnimeDesk'
foreach ($item in $folder,$data,$registry,"$base/Programs/AnimeDesk","$base/AnimeDesk") {
    if (Test-Path -LiteralPath $item) { throw 'The installer test requires a fresh profile.' }
}
$version = ([xml](Get-Content "$PSScriptRoot/../../src/AnimeDesk.csproj" -Raw)).Project.PropertyGroup[0].Version
$package = (Get-Item -LiteralPath "$PackageDir/YumeCream-$version-Setup.exe").FullName
. "$PSScriptRoot/../../build/native/Payload.ps1"
$payload = Get-YumeCreamCorePayload -CoreDir $CoreDir
$sentinel = [guid]::NewGuid().ToString('N')
[void][IO.Directory]::CreateDirectory($data)
Set-Content -LiteralPath "$data/keep.txt" -Value $sentinel -NoNewline
function Invoke-InstallerTest([string]$Exe,[int]$Expected=0,[string]$Arguments='/S') {
    $process = Start-Process -FilePath $Exe -ArgumentList $Arguments -WindowStyle Hidden -PassThru -Wait
    Write-Host "Installer $(Split-Path $Exe -Leaf) exited with $($process.ExitCode), expected $Expected."
    if ($process.ExitCode -ne $Expected) { throw "Unexpected installer exit code $($process.ExitCode)" }
    if ((Get-Content "$data/keep.txt" -Raw) -cne $sentinel) { throw 'Profile was changed' }
}
function Confirm-Installation {
    $key = Get-ItemProperty -LiteralPath $registry
    if ($key.InstallLocation -ne $folder -or $key.DisplayVersion -ne $version -or
        !(Test-Path "$folder/YumeCream.exe") -or !(Test-Path "$folder/Uninstall.exe") -or
        !(Test-Path "$folder/YumeCream.Mini.exe") -or !(Test-Path "$folder/YumeCream.Mini.dll") -or
        !(Test-Path "$folder/YumeCream.Mini.deps.json") -or !(Test-Path "$folder/YumeCream.Mini.runtimeconfig.json") -or
        (Test-Path "$folder/portable.flag") -or (Test-Path "$folder/coreclr.dll") -or
        (Test-Path "$folder/licenses/MiSans-Agreement.pdf")) { throw 'Incorrect installed application' }
    foreach ($name in $payload.Keys) {
        if ((Get-FileHash -LiteralPath (Join-Path $folder $name)).Hash -ne $payload[$name].Hash) {
            throw "Incorrect installed playback payload: $name"
        }
    }
    if (@(Get-ChildItem -LiteralPath $data -Force).Count -ne 1) { throw 'Silent install touched user data.' }
}
function Test-Removal {
    # Run the copy ourselves so that the exit code belongs to the actual uninstaller.
    $copy = Join-Path $env:RUNNER_TEMP ("yc-uninstall-" + [guid]::NewGuid().ToString('N') + ".exe")
    Copy-Item -LiteralPath "$folder/Uninstall.exe" -Destination $copy
    Invoke-InstallerTest $copy -Arguments "/S _?=$folder"
    for ($i=0; $i -lt 40; $i++) {
        if (!(Test-Path -LiteralPath $folder) -and !(Test-Path -LiteralPath $registry)) { return }
        Start-Sleep -Milliseconds 250
    }
    throw 'Uninstall incomplete'
}
Invoke-InstallerTest $package
Confirm-Installation
& "$PSScriptRoot/VerifyPackages.ps1" -PackageDir $PackageDir -CoreDir $CoreDir -InstalledDir $folder
Invoke-InstallerTest $package
Confirm-Installation

# Exercise unsafe upgrades without launching an older application or
# introducing any downloaded DLLs. Only touch this runner's fresh install.
foreach ($case in @{'coreclr.dll'=37; 'portable.flag'=40}.GetEnumerator()) {
    $marker = Join-Path $folder $case.Key
    [IO.File]::WriteAllText($marker,$sentinel)
    Invoke-InstallerTest $package -Expected $case.Value
    if ([IO.File]::ReadAllText($marker) -cne $sentinel) { throw 'Installer replaced a conflicting file.' }
    [IO.File]::Delete($marker)
    Confirm-Installation
}
$lock = Join-Path $data 'running.lock'
$held = [IO.File]::Open($lock,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
try { Invoke-InstallerTest $package -Expected 41 } finally { $held.Dispose(); [IO.File]::Delete($lock) }
Confirm-Installation

# Removing just the manifest leaves an ambiguous native component. Removing
# the rest of this verified payload models the previous app-only installer.
[IO.File]::Delete((Join-Path $folder 'licenses/native-manifest.json'))
Invoke-InstallerTest $package -Expected 38
foreach ($name in $payload.Keys) {
    if ($name -eq 'licenses\native-manifest.json') { continue }
    $file = Join-Path $folder $name
    if ((Get-FileHash -LiteralPath $file).Hash -ne $payload[$name].Hash) { throw 'Old payload was unexpectedly modified.' }
    [IO.File]::Delete($file)
}
Invoke-InstallerTest $package
Confirm-Installation
Test-Removal
Write-Host 'PASS install, portable comparison, reinstall, safe upgrade, incompatible upgrade rejection, uninstall and data retention.'
