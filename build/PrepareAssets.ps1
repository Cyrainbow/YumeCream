#requires -Version 7.0
# Assemble a local release directory from a tested build. No network access.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDir,
    [Parameter(Mandatory)][string]$CoreSources,
    [Parameter(Mandatory)][string]$DatabaseSources,
    [switch]$Lean,
    [string]$CoreDir = (Join-Path $PSScriptRoot '../artifacts/local-core')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -Raw "$root/src/AnimeDesk.csproj")).Project.PropertyGroup[0].Version
$prefix = "YumeCream-$version"
$binaryPrefix = if ($Lean) { "$prefix-Lean" } else { $prefix }
$OutputDir = (Get-Item -LiteralPath $OutputDir).FullName
$CoreSources = (Get-Item -LiteralPath $CoreSources).FullName
$target = Join-Path $OutputDir "$prefix-CoreSources.zip"
. "$PSScriptRoot/native/Payload.ps1"
$payload = Get-YumeCreamCorePayload -CoreDir $CoreDir
$lock = Get-Content -Raw "$PSScriptRoot/native/lock.json" | ConvertFrom-Json -AsHashtable
function Read-ZipText($zip,[string]$name) {
    $reader = [IO.StreamReader]::new($zip.GetEntry($name).Open())
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}
function Get-EntryHash($entry) {
    $stream = $entry.Open()
    try { return (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
    finally { $stream.Dispose() }
}
$portable = [IO.Compression.ZipFile]::OpenRead((Join-Path $OutputDir "$binaryPrefix-Portable.zip"))
try {
    foreach ($name in $payload.Keys) {
        $entry = $portable.GetEntry('YumeCream/' + $name.Replace('\','/'))
        if (!$entry -or (Get-EntryHash $entry) -ne $payload[$name].Hash) { throw "Portable build mismatch: $name" }
    }
} finally { $portable.Dispose() }
python -B "$PSScriptRoot/native/Sources.py" --verify-index $CoreSources --version $version
if ($LASTEXITCODE) { throw 'Unverified native source index.' }
$zip = [IO.Compression.ZipFile]::OpenRead($CoreSources)
try {
    $index = Read-ZipText $zip 'sources.json' | ConvertFrom-Json -AsHashtable
    if ($index.version -cne $version) { throw 'Core sources version differs from app version.' }
    $expect = @{'manifest.json'=$payload['licenses\native-manifest.json'].Hash}
    foreach ($name in 'core.py','ffmpeg.sh','Sources.py','lock.json','notices/libass-0.17.5-COPYING.txt',
                     'notices/libdovi-RUST-NOTICES.txt','notices/libplacebo-shaderc-NOTICES.txt') {
        $expect["build/native/$name"] = (Get-FileHash -LiteralPath "$PSScriptRoot/native/$name").Hash
    }
    foreach ($name in $lock.sources.Keys) { $expect["sources/$name.tar.gz"] = $lock.sources[$name].sha256 }
    foreach ($file in @($index.msys2.Values) + @($index.rust.Values)) {
        if ($file.path -cnotmatch '^(msys2/[\w.+~-]+\.src\.tar\.zst|crates/[\w.+-]+\.crate)$' -or
            $file.sha256 -notmatch '^[\da-f]{64}$') { throw "Invalid source path or digest: $($file.path)" }
        $expect.Add($file.path,$file.sha256)
    }
    $sums = @{}
    foreach ($line in (Read-ZipText $zip 'SHA256SUMS.txt') -split '\r?\n') {
        if (!$line) { continue }
        if ($line -notmatch '^([\da-f]{64})  (.+)$') { throw 'Malformed core source checksums.' }
        $sums.Add($Matches[2],$Matches[1])
    }
    if ($sums.Count -ne $expect.Count+2 -or $zip.Entries.Count -ne $sums.Count+1) {
        throw 'Unexpected dependency count. Review the source inventory for the pinned native build.'
    }
    foreach ($name in @($expect.Keys) + @('README.txt','sources.json')) {
        $entry = $zip.GetEntry($name)
        if (!$entry -or (Get-EntryHash $entry) -ne $sums[$name] -or
            ($expect.ContainsKey($name) -and $sums[$name] -ne $expect[$name])) {
            throw "Missing or mismatched core source: $name"
        }
    }
} finally { $zip.Dispose() }
if ($CoreSources -ine $target) {
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $CoreSources).Hash) {
            throw "Different core source archive already exists: $target"
        }
    } else { [IO.File]::Copy($CoreSources,$target,$false) }
}
$database=(Get-Item -LiteralPath $DatabaseSources).FullName
$databaseTarget=Join-Path $OutputDir "$prefix-DatabaseSources.zip"
python -B "$PSScriptRoot/database/Sources.py" --verify-index $database --version $version --portable (Join-Path $OutputDir "$binaryPrefix-Portable.zip")
if ($LASTEXITCODE) { throw 'Database sources do not match this package.' }
if ($database -ine $databaseTarget) {
    if (Test-Path -LiteralPath $databaseTarget) {
        if ((Get-FileHash -LiteralPath $databaseTarget).Hash -ne (Get-FileHash -LiteralPath $database).Hash) {
            throw 'Conflicting database source archive.'
        }
    } else { [IO.File]::Copy($database,$databaseTarget,$false) }
}
& "$root/packaging/source.ps1" -OutputDir $OutputDir | Out-Null
$lines = foreach ($name in "$binaryPrefix-Setup.exe","$binaryPrefix-Portable.zip","$prefix-Source.zip","$prefix-CoreSources.zip","$prefix-DatabaseSources.zip") {
    $file = Join-Path $OutputDir $name
    & 7z.exe t -bd $file | Out-Null
    if ($LASTEXITCODE) { throw "Invalid archive: $name" }
    (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant() + '  ' + $name
}
$lines | Set-Content -LiteralPath (Join-Path $OutputDir 'SHA256SUMS.txt') -Encoding utf8
$lines
