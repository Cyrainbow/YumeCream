#requires -Version 7.0
# Run the real NSIS lifecycle exclusively on a disposable GitHub-hosted VM.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageDir, [Parameter(Mandatory)][string]$LeanDir)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:HOSTED_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -ne 'workflow_dispatch' -or $env:GITHUB_REF -ne 'refs/heads/main' -or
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
$full = (Get-Item "$PackageDir/YumeCream-$version-Setup.exe").FullName
$lean = (Get-Item "$LeanDir/YumeCream-$version-Lean-Setup.exe").FullName
$sentinel = [guid]::NewGuid().ToString('N')
[void][IO.Directory]::CreateDirectory($data)
Set-Content -LiteralPath "$data/keep.txt" -Value $sentinel -NoNewline
function Invoke-InstallerTest([string]$Exe,[switch]$Reject) {
    $process = Start-Process -FilePath $Exe -ArgumentList '/S' -WindowStyle Hidden -PassThru -Wait
    if (($process.ExitCode -eq 0) -eq [bool]$Reject) { throw "Unexpected installer exit code $($process.ExitCode)" }
    if ((Get-Content "$data/keep.txt" -Raw) -cne $sentinel) { throw 'Profile was changed' }
}
function Confirm-Installation([bool]$Bundled) {
    $key = Get-ItemProperty -LiteralPath $registry
    if ($key.InstallLocation -ne $folder -or $key.DisplayVersion -ne $version -or
        !(Test-Path "$folder/YumeCream.exe") -or !(Test-Path "$folder/Uninstall.exe") -or
        !(Test-Path "$folder/libmpv-2.dll") -or (Test-Path "$folder/portable.flag") -or
        (Test-Path "$folder/coreclr.dll") -ne $Bundled) { throw 'Incorrect installed application' }
}
function Test-Removal {
    Invoke-InstallerTest "$folder/Uninstall.exe"
    if ((Test-Path "$folder/YumeCream.exe") -or (Test-Path $registry)) { throw 'Uninstall incomplete' }
}
Invoke-InstallerTest $full
Confirm-Installation $true
Invoke-InstallerTest $full
Confirm-Installation $true
Invoke-InstallerTest $lean -Reject
Confirm-Installation $true
Test-Removal
Invoke-InstallerTest $lean
Confirm-Installation $false
Test-Removal
Write-Host 'PASS installation, reinstall, incompatible upgrade rejection, Lean install, both uninstalls and data retention.'
