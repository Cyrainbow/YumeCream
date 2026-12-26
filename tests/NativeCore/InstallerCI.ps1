#requires -Version 7.0
# Run the real NSIS lifecycle exclusively on a disposable GitHub-hosted VM.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageDir, [string]$LeanDir, [switch]$Public)
$ErrorActionPreference = 'Stop'
$event = if ($Public) { 'push' } else { 'workflow_dispatch' }
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:HOSTED_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -ne $event -or $env:GITHUB_REF -ne 'refs/heads/main' -or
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
if ($Public) {
    $package = (Get-Item "$PackageDir/YumeCream-$version-Public-Setup.exe").FullName
} else {
    $full = (Get-Item "$PackageDir/YumeCream-$version-Setup.exe").FullName
    $lean = (Get-Item "$LeanDir/YumeCream-$version-Lean-Setup.exe").FullName
}
$sentinel = [guid]::NewGuid().ToString('N')
[void][IO.Directory]::CreateDirectory($data)
Set-Content -LiteralPath "$data/keep.txt" -Value $sentinel -NoNewline
function Invoke-InstallerTest([string]$Exe,[int]$Expected=0,[string]$Arguments='/S') {
    $process = Start-Process -FilePath $Exe -ArgumentList $Arguments -WindowStyle Hidden -PassThru -Wait
    Write-Host "Installer $(Split-Path $Exe -Leaf) exited with $($process.ExitCode), expected $Expected."
    if ($process.ExitCode -ne $Expected) { throw "Unexpected installer exit code $($process.ExitCode)" }
    if ((Get-Content "$data/keep.txt" -Raw) -cne $sentinel) { throw 'Profile was changed' }
}
function Confirm-Installation([bool]$Bundled) {
    $key = Get-ItemProperty -LiteralPath $registry
    if ($key.InstallLocation -ne $folder -or $key.DisplayVersion -ne $version -or
        !(Test-Path "$folder/YumeCream.exe") -or !(Test-Path "$folder/Uninstall.exe") -or
        (Test-Path "$folder/libmpv-2.dll") -eq [bool]$Public -or (Test-Path "$folder/portable.flag") -or
        (Test-Path "$folder/coreclr.dll") -ne $Bundled) { throw 'Incorrect installed application' }
}
function Test-Removal {
    # Run the copy ourselves so that the exit code belongs to the actual uninstaller.
    $copy = Join-Path $env:RUNNER_TEMP ("yc-uninstall-" + [guid]::NewGuid().ToString('N') + ".exe")
    Copy-Item -LiteralPath "$folder/Uninstall.exe" -Destination $copy
    Invoke-InstallerTest $copy -Arguments "/S _?=$folder"
    for ($i=0; $i -lt 40; $i++) {
        if (!(Test-Path "$folder/YumeCream.exe") -and !(Test-Path "$folder/Uninstall.exe") -and
            !(Test-Path "$folder/coreclr.dll") -and !(Test-Path $registry)) { return }
        Start-Sleep -Milliseconds 250
    }
    throw 'Uninstall incomplete'
}
if ($Public) {
    Invoke-InstallerTest $package
    Confirm-Installation $false
    & "$PSScriptRoot/VerifyPackages.ps1" -PackageDir $PackageDir -InstalledDir $folder -Public
    Invoke-InstallerTest $package
    Confirm-Installation $false
    if (@(Get-ChildItem -LiteralPath $data -Force).Count -ne 1) { throw 'Silent install touched user data.' }
    # A leftover private component must prevent an in-place upgrade.
    $sentinelDll = Join-Path $folder 'libmpv-2.dll'
    [IO.File]::WriteAllText($sentinelDll,$sentinel)
    Invoke-InstallerTest $package -Expected 38
    if ([IO.File]::ReadAllText($sentinelDll) -cne $sentinel) { throw 'Private component was replaced.' }
    [IO.File]::Delete($sentinelDll)
    Test-Removal
    Write-Host 'PASS Public install, portable comparison, reinstall, private upgrade rejection, removal and data retention.'
    return
}
Invoke-InstallerTest $full
Confirm-Installation $true
& "$PSScriptRoot/VerifyPackages.ps1" -PackageDir $PackageDir -InstalledDir $folder
Invoke-InstallerTest $full
Confirm-Installation $true
Invoke-InstallerTest $lean -Expected 37
Confirm-Installation $true
Test-Removal
Invoke-InstallerTest $lean
Confirm-Installation $false
& "$PSScriptRoot/VerifyPackages.ps1" -PackageDir $LeanDir -InstalledDir $folder -Lean
Test-Removal
Write-Host 'PASS installation, reinstall, incompatible upgrade rejection, Lean install, both uninstalls and data retention.'
