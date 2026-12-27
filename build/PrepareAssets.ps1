#requires -Version 7.0
# Assemble a local release directory from a tested build. No network access.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDir,
    [Parameter(Mandatory)][string]$CoreSources,
    [Parameter(Mandatory)][string]$DatabaseSources,
    [string]$CoreDir = (Join-Path $PSScriptRoot '../artifacts/local-core')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -Raw "$root/src/AnimeDesk.csproj")).Project.PropertyGroup[0].Version
$prefix = "YumeCream-$version"
. "$PSScriptRoot/InstallerPayload.ps1"
$OutputDir = (Get-Item -LiteralPath $OutputDir -Force).FullName
Assert-YumeCreamCandidateDirectory $OutputDir $version
# Do not touch existing source snapshots, checksum files, unrelated archives
# or the output of any previous release, even when the version is unchanged.
$allowed = "$prefix-Setup.exe","$prefix-Portable.zip","$prefix-CoreSources.zip","$prefix-DatabaseSources.zip"
foreach ($file in Get-ChildItem -LiteralPath $OutputDir -Force) {
    if ($file.Name -cnotin $allowed -or $file.PSIsContainer -or $file.LinkType -or
        $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected candidate file: $($file.Name). Use PublicAssets.ps1 for an already assembled release."
    }
}
foreach ($required in "$OutputDir/$prefix-Setup.exe","$OutputDir/$prefix-Portable.zip",$CoreSources,$DatabaseSources) {
    $item = Get-Item -LiteralPath $required -Force
    if ($item.PSIsContainer -or $item.LinkType -or !$item.Length -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Expected a nonempty regular release input file.'
    }
}
$CoreSources = (Get-Item -LiteralPath $CoreSources).FullName
$target = Join-Path $OutputDir "$prefix-CoreSources.zip"
if ($CoreSources -ine $target) {
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $CoreSources).Hash) {
            throw "Different core source archive already exists: $target"
        }
    } else { [IO.File]::Copy($CoreSources,$target,$false) }
}
$database=(Get-Item -LiteralPath $DatabaseSources).FullName
$databaseTarget=Join-Path $OutputDir "$prefix-DatabaseSources.zip"
if ($database -ine $databaseTarget) {
    if (Test-Path -LiteralPath $databaseTarget) {
        if ((Get-FileHash -LiteralPath $databaseTarget).Hash -ne (Get-FileHash -LiteralPath $database).Hash) {
            throw 'Conflicting database source archive.'
        }
    } else { [IO.File]::Copy($database,$databaseTarget,$false) }
}
& "$root/packaging/source.ps1" -OutputDir $OutputDir | Out-Null
& "$PSScriptRoot/PublicAssets.ps1" -OutputDir $OutputDir -CoreDir $CoreDir -CreateChecksums
