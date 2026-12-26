#requires -Version 7.0
# Retain the familiar entry point. Never fetch or install a prebuilt libmpv.
[CmdletBinding()]
param(
    [string]$CoreDir = (Join-Path $PSScriptRoot '../artifacts/local-core'),
    [string]$Cache = (Join-Path $PSScriptRoot '../.work/oss'),
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'native/Payload.ps1')
$CoreDir = [IO.Path]::GetFullPath($CoreDir, $PWD.Path)
if (!(Test-Path -LiteralPath $CoreDir)) {
    $options = @('-B', (Join-Path $PSScriptRoot 'native/core.py'), '--cache', $Cache, '--output', $CoreDir)
    if ($Offline) { $options += '--offline' }
    & python.exe @options
    if ($LASTEXITCODE) { throw 'Self-build failed. Check the toolchain and pinned source archives.' }
}
$native = Get-YumeCreamCorePayload -CoreDir $CoreDir
Write-Output "Verified playback core in $CoreDir"
Write-Output "libmpv SHA256 $($native['libmpv-2.dll'].Hash)"
