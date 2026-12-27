#requires -Version 7.0
# For local trusted release candidates. Extract the NSIS payload without touching HKCU.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PackageDir,
    [string] $CoreDir = (Join-Path $PSScriptRoot '../../artifacts/local-core'),
    [string] $InstalledDir,
    [switch] $Gpu,
    [switch] $Lean,
    [switch] $Public
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$version = ([xml](Get-Content -Raw "$root/src/AnimeDesk.csproj")).Project.PropertyGroup[0].Version
$prefix = "YumeCream-$version"
if ($Public) { $prefix += '-Public'; $Lean=$true }
elseif ($Lean) { $prefix += '-Lean' }
$setup = (Get-Item -LiteralPath (Join-Path $PackageDir "$prefix-Setup.exe")).FullName
$zip = (Get-Item -LiteralPath (Join-Path $PackageDir "$prefix-Portable.zip")).FullName
$stage = Join-Path $root ('.work/verify-' + [guid]::NewGuid().ToString('N'))
Write-Host "Verifying extracted packages at $stage"
foreach ($archive in $setup,$zip) {
    & 7z.exe t -bd $archive | Out-Null
    if ($LASTEXITCODE) { throw "Archive is corrupt: $archive" }
}
$installed = Join-Path "$stage/setup" '$R1'
if ($InstalledDir) {
    # Test the exact files produced by NSIS on the ephemeral host. Its uninstall
    # program is created by WriteUninstaller and is not part of the application.
    $real = (Get-Item -LiteralPath $InstalledDir).FullName
    if (!(Test-Path -LiteralPath "$real/Uninstall.exe" -PathType Leaf)) { throw 'Missing uninstaller' }
    [void][IO.Directory]::CreateDirectory($installed)
    foreach ($item in Get-ChildItem -LiteralPath $real -Force -Recurse) {
        if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected link in installation' }
        $name = [IO.Path]::GetRelativePath($real,$item.FullName)
        if ($item.PSIsContainer -or $name -ieq 'Uninstall.exe') { continue }
        $dest = Join-Path $installed $name
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        [IO.File]::Copy($item.FullName,$dest,$false)
    }
    Write-Host 'Checking the real installation against the portable archive.'
} else {
    & 7z.exe x -bd -y "-o$stage/setup" $setup '-ir!$R1\*' | Out-Null
    if ($LASTEXITCODE) { throw 'Cannot extract NSIS payload' }
    # Some 7-Zip versions reconstruct WriteUninstaller's output. It belongs to
    # Setup only, just like the uninstaller excluded from InstalledDir above.
    $uninstaller = Join-Path $installed 'Uninstall.exe'
    if (Test-Path -LiteralPath $uninstaller) {
        $item = Get-Item -LiteralPath $uninstaller -Force
        if ($item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            $item.Name -cne 'Uninstall.exe' -or !$item.Length) { throw 'Invalid NSIS uninstaller entry' }
        [IO.File]::Move($item.FullName, (Join-Path $stage 'Uninstall.exe'))
        Write-Host 'Separated the setup-only NSIS uninstaller from the shared application files.'
    }
}
[IO.Compression.ZipFile]::ExtractToDirectory($zip, "$stage/portable")
$portable = Join-Path "$stage/portable" 'YumeCream'
if (@(Get-ChildItem -LiteralPath "$stage/portable" -Force).Count -ne 1 -or
    (Get-Item -LiteralPath "$portable/portable.flag").Length -ne 0 -or
    (Test-Path -LiteralPath "$installed/portable.flag")) { throw 'Unexpected installation mode' }
function Read-Payload([string]$Directory) {
    $checksums = @{}
    foreach ($entry in Get-ChildItem -LiteralPath $Directory -Force -Recurse) {
        if ($entry.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "Unexpected link: $entry" }
        if ($entry.PSIsContainer) { continue }
        $name = [IO.Path]::GetRelativePath($Directory, $entry.FullName)
        if ($entry.Extension -in '.pdb','.ttf','.otf','.ttc','.woff','.woff2','.db','.sqlite') { throw "Unexpected file: $name" }
        $checksums[$name] = (Get-FileHash -LiteralPath $entry.FullName).Hash
    }
    return $checksums
}
$a = Read-Payload $installed
$b = Read-Payload $portable
if ($b.Count -ne $a.Count+1) {
    $diff = Compare-Object -ReferenceObject @($a.Keys) -DifferenceObject @($b.Keys) | Select-Object -First 12
    throw "Setup files $($a.Count), portable files $($b.Count). Differences $($diff | Out-String)"
}
foreach ($name in $a.Keys) {
    if ($b[$name] -ne $a[$name]) { throw "Packages differ: $name" }
}
# pack.ps1 checks all allowed names, the complete native payload and the embedded fonts.
# NSIS may add a second copy of its license at the package root after publishing.
$extra = Join-Path $installed 'NSIS-COPYING.txt'
if ($a.ContainsKey('NSIS-COPYING.txt')) {
    if ($a['NSIS-COPYING.txt'] -ne $a['licenses\nsis-COPYING.txt']) { throw 'Unexpected NSIS notice' }
    [IO.File]::Move($extra,"$stage/NSIS-COPYING.txt")
}
try {
    & "$root/packaging/pack.ps1" -CoreDir $CoreDir -PublishDir $installed -Version $version -ValidateOnly -Lean:$Lean -Public:$Public
} finally {
    if (Test-Path -LiteralPath "$stage/NSIS-COPYING.txt") { [IO.File]::Move("$stage/NSIS-COPYING.txt",$extra) }
}
. "$root/build/MiSans.Resources.ps1"
Assert-YumeCreamFontResources -Directory $portable -Embedded (!$Lean)
$mode = if ($Lean) { 'System fonts and external .NET 10 Desktop Runtime' } else { 'Embedded MiSans' }
Write-Host "PASS $($a.Count) identical files plus empty portable.flag. $mode verified in both."
if ($Public) {
    if ($a.ContainsKey('libmpv-2.dll') -or $a.ContainsKey('coreclr.dll') -or $a.ContainsKey('licenses\MiSans-Agreement.pdf')) { throw 'Bundled component in public output.' }
    Write-Host 'PASS public package inventory. No bundled native player, fonts or runtime.'
    return
}
Write-Host "libmpv SHA256 $($a['libmpv-2.dll'])"
& "$PSScriptRoot/Run.ps1" -Gpu:$Gpu -Dll @("$installed/libmpv-2.dll","$portable/libmpv-2.dll")
