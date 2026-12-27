#requires -Version 7.0
# Compiler inputs only. No font is installed in Windows or a user's profile.
[CmdletBinding()]
param([switch]$Offline)
$ErrorActionPreference='Stop'
$folder=(Get-Item -LiteralPath "$PSScriptRoot/../src/Fonts").FullName
if ((Get-Item -LiteralPath $folder).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {throw 'Fonts directory is a link.'}
. "$PSScriptRoot/MiSans.Resources.ps1"
$faces=Get-SourceHanSansPins
foreach ($entry in $faces.GetEnumerator()) {
    $name=$entry.Key
    $destination=Join-Path $folder $name
    if (Test-Path -LiteralPath $destination) {
        $file=Get-Item -Force -LiteralPath $destination
        if ($file.PSIsContainer -or $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            (Get-FileHash -LiteralPath $destination).Hash -ne $entry.Value) {
            throw "Unexpected font file $name. Check this checkout before attempting to build."
        }
        continue
    }
    if ($Offline) {throw "Missing font $name. Run build/PrepareFonts.ps1 before going offline."}
    $temporary=Join-Path $folder ('.font-'+[guid]::NewGuid().ToString('N')+'.tmp')
    try {
        $url="https://raw.githubusercontent.com/adobe-fonts/source-han-sans/2.005R/SubsetOTF/CN/$name"
        & curl.exe --disable --fail --silent --show-error --proto '=https' --connect-timeout 12 --max-time 90 --retry 2 --retry-delay 3 --output $temporary $url
        if ($LASTEXITCODE) {throw "Could not fetch $name from Adobe. Retry or provide the pinned OTF under src/Fonts."}
        if ((Get-FileHash -LiteralPath $temporary).Hash -ne $entry.Value) {throw "Source Han Sans hash mismatch: $name"}
        [IO.File]::Move($temporary,$destination,$false)
    } finally { [IO.File]::Delete($temporary) }
}
Write-Host 'Verified Source Han Sans CN 2.005R (Regular, Medium and Bold).'
