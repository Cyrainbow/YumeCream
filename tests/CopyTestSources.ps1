#requires -Version 7.0
# Stage the same source tree in each isolated WPF test. New feature directories
# must not require another hard-coded directory list in every harness.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Root,[Parameter(Mandatory)][string]$Work,
      [switch]$IncludeMini,[switch]$AllowLegacyFonts)
$ErrorActionPreference='Stop'
function Copy-VerificationTree([string]$From,[string]$To) {
    [void][IO.Directory]::CreateDirectory($To)
    foreach ($entry in Get-ChildItem -LiteralPath $From) {
        if ($entry.Name -in 'obj','bin','Data','native','packages','cache','images','shots','backups','.vs','.git','.work','.tools') {continue}
        if ($entry.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {throw "Unexpected link in source: $($entry.Name)"}
        $target=Join-Path $To $entry.Name
        if ($entry.PSIsContainer) {
            Copy-VerificationTree -From $entry.FullName -To $target
        } elseif ($entry.Extension -in '.cs','.xaml','.csproj','.manifest','.ico' -or $entry.Name -eq 'packages.lock.json') {
            Copy-Item -LiteralPath $entry.FullName -Destination $target
        }
    }
}
Copy-VerificationTree -From "$Root/src" -To "$Work/src"
if ($IncludeMini) {Copy-VerificationTree -From "$Root/mini" -To "$Work/mini"}
if (!$AllowLegacyFonts -or (Test-Path -LiteralPath "$Root/src/Fonts/UiFonts.props")) {
    & "$PSScriptRoot/CopyTestFonts.ps1" -Root $Root -Work $Work
}
