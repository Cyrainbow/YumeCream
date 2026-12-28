#requires -Version 7.0
# Final, offline check of the release directory. Do not install or execute any payload.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDir,
      [string]$CoreDir=(Join-Path $PSScriptRoot '../artifacts/local-core'),
      [switch]$CreateChecksums)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -Raw -LiteralPath "$root/src/AnimeDesk.csproj")).Project.PropertyGroup[0].Version
if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw 'Invalid project version.' }
$prefix = "YumeCream-$version"
$setup = "$prefix-Setup.exe"
$portable = "$prefix-Portable.zip"
$source = "$prefix-Source.zip"
$database = "$prefix-DatabaseSources.zip"
$coreArchive = "$prefix-CoreSources.zip"
$packages = $setup,$portable,$source,$database,$coreArchive
$CoreDir = (Get-Item -LiteralPath $CoreDir).FullName
. "$PSScriptRoot/native/Payload.ps1"
$native = Get-YumeCreamCorePayload -CoreDir $CoreDir
$sums = 'SHA256SUMS.txt'
. "$PSScriptRoot/InstallerPayload.ps1"
$OutputDir = (Get-Item -LiteralPath $OutputDir -Force).FullName
Assert-YumeCreamCandidateDirectory $OutputDir $version
function Assert-ReleaseFiles([bool]$IncludeChecksums) {
    $allowed = [Collections.Generic.HashSet[string]]::new([string[]]$packages, [StringComparer]::Ordinal)
    if ($IncludeChecksums) { [void]$allowed.Add($sums) }
    foreach ($item in Get-ChildItem -Force -LiteralPath $OutputDir) {
        if (!$allowed.Remove($item.Name) -or $item.PSIsContainer -or $item.LinkType -or
            $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected item or link in release: $($item.Name)"
        }
    }
    if ($allowed.Count) { throw "Missing release file: $($allowed -join ', ')" }
}
function Get-ReleaseHashes {
    foreach ($name in $packages) {
        (Get-FileHash -LiteralPath (Join-Path $OutputDir $name) -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $name
    }
}
# Zip paths must be ordinary files under a single, unambiguous name on Windows.
function Assert-ZipFiles($archive) {
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $total = 0L
    foreach ($entry in $archive.Entries) {
        $name = $entry.FullName
        $mode = ($entry.ExternalAttributes -shr 16) -band 0xF000
        $total += $entry.Length
        if (!$names.Add($name) -or $mode -notin 0,0x8000 -or ($entry.ExternalAttributes -band 0x410) -or
            $name -match '(^|/)(\.{1,2}|)(/|$)|[\\:\x00-\x1f]|[. ](/|$)' -or $total -gt 1GB) {
            throw "Invalid ZIP entry: $name"
        }
    }
}
function Get-ZipEntryHash($entry) {
    $stream = $entry.Open()
    try { (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
    finally { $stream.Dispose() }
}

Assert-ReleaseFiles (!$CreateChecksums)
$checksum = Join-Path $OutputDir $sums
$hashes = @(Get-ReleaseHashes)
function Assert-Checksums {
    $actual = [IO.File]::ReadAllLines($checksum)
    if ($actual.Count -ne $hashes.Count -or (Compare-Object $hashes $actual -CaseSensitive)) {
        throw 'Checksums do not match the package set. Rebuild in a new directory.'
    }
}
if (!$CreateChecksums) { Assert-Checksums }
$docs = 'README.md','USAGE.md','THIRD-PARTY.md','LICENSE','LICENSE-AUDIT.md'
$docs += @(Get-ChildItem -LiteralPath "$root/licenses" -Filter '*.txt' -File | ForEach-Object { 'licenses/' + $_.Name })
$payload = @('YumeCream.exe','YumeCream.dll','Microsoft.Data.Sqlite.dll','e_sqlite3.dll',
    'YumeCream.Mini.exe','YumeCream.Mini.dll','YumeCream.Mini.deps.json','YumeCream.Mini.runtimeconfig.json',
    'SQLitePCLRaw.batteries_v2.dll','SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.e_sqlite3.dll',
    'YumeCream.deps.json','YumeCream.runtimeconfig.json','NSIS-COPYING.txt') + $docs
$payload += @($native.Keys | ForEach-Object { $_.Replace('\','/') })
$CoreSources = Join-Path $OutputDir $coreArchive
$lock = Get-Content -Raw "$PSScriptRoot/native/lock.json" | ConvertFrom-Json -AsHashtable
function Read-ZipText($zip,[string]$name) {
    $reader = [IO.StreamReader]::new($zip.GetEntry($name).Open())
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}
python -B "$PSScriptRoot/native/Sources.py" --verify-index $CoreSources --version $version
if ($LASTEXITCODE) { throw 'Unverified native source index.' }
$zip = [IO.Compression.ZipFile]::OpenRead($CoreSources)
try {
    Assert-ZipFiles $zip
    if ($zip.GetEntry('SHA256SUMS.txt').Length -gt 1MB) { throw 'Unexpected native hash list size.' }
    $index = Read-ZipText $zip 'sources.json' | ConvertFrom-Json -AsHashtable
    if ($index.version -cne $version) { throw 'Core sources version differs from app version.' }
    $expect = @{'manifest.json'=$native['licenses\native-manifest.json'].Hash}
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
    $nativeHashes = @{}
    foreach ($line in (Read-ZipText $zip 'SHA256SUMS.txt') -split '\r?\n') {
        if (!$line) { continue }
        if ($line -notmatch '^([\da-f]{64})  (.+)$') { throw 'Malformed core source checksums.' }
        $nativeHashes.Add($Matches[2],$Matches[1])
    }
    if ($nativeHashes.Count -ne $expect.Count+2 -or $zip.Entries.Count -ne $nativeHashes.Count+1) {
        throw 'Unexpected dependency count. Review the source inventory for the pinned native build.'
    }
    foreach ($name in @($expect.Keys) + @('README.txt','sources.json')) {
        $entry = $zip.GetEntry($name)
        if (!$entry -or (Get-ZipEntryHash $entry) -ne $nativeHashes[$name] -or
            ($expect.ContainsKey($name) -and $nativeHashes[$name] -ne $expect[$name])) {
            throw "Missing or mismatched core source: $name"
        }
    }
} finally { $zip.Dispose() }
$archives = @{}
Push-Location -LiteralPath $root
try {
    foreach ($name in $source,$database,$portable) {
        $archives[$name] = [IO.Compression.ZipFile]::OpenRead((Join-Path $OutputDir $name))
        Assert-ZipFiles $archives[$name]
    }
    & python -X utf8 -B "$PSScriptRoot/database/Sources.py" --version $version --verify-index (Join-Path $OutputDir $database) --portable (Join-Path $OutputDir $portable)
    if ($LASTEXITCODE) { throw 'Database sources, package lock or DLL hashes do not match.' }

    $zip = $archives[$portable]
    $names = [Collections.Generic.HashSet[string]]::new([string[]]($payload + 'portable.flag'), [StringComparer]::Ordinal)
    foreach ($entry in $zip.Entries) {
        if (!$entry.FullName.StartsWith('YumeCream/', [StringComparison]::Ordinal) -or
            !$names.Remove($entry.FullName.Substring('YumeCream/'.Length))) {
            throw "Unexpected portable entry: $($entry.FullName)"
        }
    }
    if ($names.Count) { throw "Missing files: $($names -join ', ')" }
    if ($zip.GetEntry('YumeCream/portable.flag').Length) { throw 'Expected an empty portable.flag.' }
    foreach ($relative in $docs + 'NSIS-COPYING.txt') {
        $original = if ($relative -ceq 'NSIS-COPYING.txt') { 'licenses/nsis-COPYING.txt' } else { $relative }
        if ((Get-ZipEntryHash $zip.GetEntry("YumeCream/$relative")) -ne
            (Get-ZipEntryHash $archives[$source].GetEntry("YumeCream/$original"))) {
            throw "Portable notices or documentation differ from source: $relative"
        }
    }
    # Use the same independent WPF and package checks as the packaging step.
    # Extract only the exact allow-list above, never any user-supplied path.
    $temp = Join-Path ([IO.Path]::GetTempPath()) ('YumeCream-public-' + [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $temp
    try {
        foreach ($relative in $payload) {
            if ($relative -ceq 'NSIS-COPYING.txt') { continue }
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName((Join-Path $temp $relative)))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("YumeCream/$relative"), (Join-Path $temp $relative))
        }
        & "$root/packaging/pack.ps1" -PublishDir $temp -CoreDir $CoreDir -Version $version -ValidateOnly
        $file = [IO.File]::OpenRead("$temp/YumeCream.dll")
        try {
            $pe = [Reflection.PortableExecutable.PEReader]::new($file)
            $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            $features = [Collections.Generic.HashSet[string]]::new([string[]]@('LocalPlayerCore','LocalMiSans','MiSansSetup'), [StringComparer]::Ordinal)
            foreach ($handle in $metadata.TypeDefinitions) {
                $type = $metadata.GetTypeDefinition($handle)
                if ($metadata.GetString($type.Namespace) -ceq 'AnimeDesk') {
                    if ($metadata.GetString($type.Name) -ceq 'PlaybackSetup') { throw 'Obsolete playback downloader.' }
                    [void]$features.Remove($metadata.GetString($type.Name))
                }
            }
            if ($features.Count) { throw "Missing setup support: $($features -join ', ')" }
        } finally {
            if ($pe) { $pe.Dispose() }
            $file.Dispose()
        }
        $assembly = [Reflection.AssemblyName]::GetAssemblyName("$temp/YumeCream.dll")
        $hostInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo("$temp/YumeCream.exe")
        if ($assembly.Name -cne 'YumeCream' -or $assembly.Version.ToString() -cne "$version.0" -or
            $hostInfo.ProductName -cne 'YumeCream' -or $hostInfo.FileVersion -cne "$version.0") {
            throw 'Wrong application host or assembly version.'
        }
        $deps = Get-Content -LiteralPath "$temp/YumeCream.deps.json" -Raw | ConvertFrom-Json -AsHashtable
        $target = $deps.runtimeTarget.name
        $runtime = (Get-Content -LiteralPath "$temp/YumeCream.runtimeconfig.json" -Raw | ConvertFrom-Json -AsHashtable).runtimeOptions
        if ($target -cne '.NETCoreApp,Version=v10.0/win-x64' -or !$deps.targets[$target].Contains("YumeCream/$version") -or
            $deps.libraries.Count -ne 7 -or (Compare-Object @($deps.libraries.Keys) @($deps.targets[$target].Keys) -CaseSensitive) -or
            $runtime.tfm -cne 'net10.0' -or $runtime.includedFrameworks -or $runtime.frameworks.Count -ne 2) {
            throw 'Expected framework-dependent .NET 10 x64 output with only the locked database dependencies.'
        }
        foreach ($framework in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') {
            if (@($runtime.frameworks | Where-Object { $_.name -ceq $framework -and $_.version -match '^10\.0\.\d+$' }).Count -ne 1) {
                throw "Missing external framework: $framework"
            }
        }
    } finally {
        # Only the exact allow-listed files were unpacked in this private directory.
        foreach ($relative in $payload) { [IO.File]::Delete((Join-Path $temp $relative)) }
        [IO.Directory]::GetDirectories($temp,'*',[IO.SearchOption]::AllDirectories) |
            Sort-Object Length -Descending | ForEach-Object { [IO.Directory]::Delete($_) }
        [IO.Directory]::Delete($temp)
    }
} finally {
    foreach ($archive in $archives.Values) { $archive.Dispose() }
    Pop-Location
}

Assert-YumeCreamInstaller -Installer (Join-Path $OutputDir $setup) -Portable (Join-Path $OutputDir $portable) -Version $version
foreach ($name in $packages) {
    & 7z.exe t -bd (Join-Path $OutputDir $name) | Out-Null
    if ($LASTEXITCODE) { throw "Unreadable package: $name" }
}
Write-Host 'Verified package inventory, database, dependencies and setup support.'
# Never issue checksums for a pre-commit build or a source snapshot from another history.
Push-Location -LiteralPath $root
try {
    & python -X utf8 -B "$PSScriptRoot/SourceGuard.py" --archive (Join-Path $OutputDir $source)
    if ($LASTEXITCODE) { throw 'Source archive differs from the reviewed main history.' }
    $snapshot = [IO.Compression.ZipFile]::OpenRead((Join-Path $OutputDir $source))
    try {
        foreach ($entry in $snapshot.Entries) {
            $relative = $entry.FullName.Substring('YumeCream/'.Length)
            $local = Get-Item -LiteralPath (Join-Path $root $relative) -Force
            if ($local.PSIsContainer -or $local.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
                (Get-ZipEntryHash $entry) -ne (Get-FileHash -LiteralPath $local.FullName).Hash) {
                throw "Working copy differs from the release source: $relative"
            }
        }
    } finally { $snapshot.Dispose() }
} finally { Pop-Location }
Assert-ReleaseFiles (!$CreateChecksums)
if (Compare-Object $hashes @(Get-ReleaseHashes) -CaseSensitive) { throw 'Release files changed during validation.' }
if ($CreateChecksums) {
    # Never regenerate checksums over a previously approved or invalid release.
    $pending = $checksum + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllLines($pending, [string[]]$hashes)
        [IO.File]::Move($pending, $checksum, $false)
    } finally {
        [IO.File]::Delete($pending)
    }
}
Assert-ReleaseFiles $true
Assert-Checksums
$hashes
