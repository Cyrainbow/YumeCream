#requires -Version 7.0
# Final, offline check of the Public release directory. Do not install or execute any payload.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -Raw -LiteralPath "$root/src/AnimeDesk.csproj")).Project.PropertyGroup[0].Version
if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw 'Invalid project version.' }
$prefix = "YumeCream-$version"
$setup = "$prefix-Public-Setup.exe"
$portable = "$prefix-Public-Portable.zip"
$source = "$prefix-Source.zip"
$database = "$prefix-DatabaseSources.zip"
$packages = $setup,$portable,$source,$database
$sums = 'SHA256SUMS.txt'
$folder = Get-Item -Force -LiteralPath $OutputDir
if (!$folder.PSIsContainer -or $folder.PSProvider.Name -ne 'FileSystem') { throw 'Expected a local release directory.' }
for ($parent = $folder; $parent; $parent = $parent.Parent) {
    if ($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "Linked directory: $parent" }
}
$OutputDir = $folder.FullName
function Assert-ReleaseFiles {
    $allowed = [Collections.Generic.HashSet[string]]::new([string[]]($packages + $sums), [StringComparer]::Ordinal)
    foreach ($item in Get-ChildItem -Force -LiteralPath $OutputDir) {
        if (!$allowed.Remove($item.Name) -or $item.PSIsContainer -or $item.LinkType -or
            $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected item or link in Public release: $($item.Name)"
        }
    }
    if ($allowed.Count -gt 1 -or ($allowed.Count -and !$allowed.Contains($sums))) {
        throw "Missing Public release file: $(($allowed | Where-Object { $_ -ne $sums }) -join ', ')"
    }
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
            $name -match '(^|/)(\.{1,2}|)(/|$)|[\\:\x00-\x1f]|[. ](/|$)' -or $total -gt 100MB) {
            throw "Invalid ZIP entry: $name"
        }
    }
}
function Get-ZipEntryHash($entry) {
    $stream = $entry.Open()
    try { (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
    finally { $stream.Dispose() }
}

Assert-ReleaseFiles
$hashes = @(Get-ReleaseHashes)
$docs = 'README.md','USAGE.md','THIRD-PARTY.md','LICENSE','LICENSE-AUDIT.md'
$docs += @(Get-ChildItem -LiteralPath "$root/licenses" -Filter '*.txt' -File | ForEach-Object { 'licenses/' + $_.Name })
$payload = @('YumeCream.exe','YumeCream.dll','Microsoft.Data.Sqlite.dll','e_sqlite3.dll',
    'SQLitePCLRaw.batteries_v2.dll','SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.e_sqlite3.dll',
    'YumeCream.deps.json','YumeCream.runtimeconfig.json','NSIS-COPYING.txt') + $docs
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
            throw "Unexpected Public portable entry: $($entry.FullName)"
        }
    }
    if ($names.Count) { throw "Missing Public files: $($names -join ', ')" }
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
        $null = [IO.Directory]::CreateDirectory("$temp/licenses")
        foreach ($relative in $payload) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("YumeCream/$relative"), (Join-Path $temp $relative))
        }
        & "$PSScriptRoot/LicenseCheck.ps1" -PublishDir $temp -Lean
        . "$PSScriptRoot/MiSans.Resources.ps1"
        Assert-YumeCreamFontResources -Directory $temp -Embedded $false
        # A Lean assembly with its bundled libraries stripped would leave playback unusable.
        $file = [IO.File]::OpenRead("$temp/YumeCream.dll")
        try {
            $pe = [Reflection.PortableExecutable.PEReader]::new($file)
            $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            $features = [Collections.Generic.HashSet[string]]::new([string[]]@('LocalPlayerCore','PlaybackSetup','MiSansSetup'), [StringComparer]::Ordinal)
            foreach ($handle in $metadata.TypeDefinitions) {
                $type = $metadata.GetTypeDefinition($handle)
                if ($metadata.GetString($type.Namespace) -ceq 'AnimeDesk') {
                    [void]$features.Remove($metadata.GetString($type.Name))
                }
            }
            if ($features.Count) { throw "Missing Public setup support: $($features -join ', ')" }
        } finally {
            if ($pe) { $pe.Dispose() }
            $file.Dispose()
        }
        $assembly = [Reflection.AssemblyName]::GetAssemblyName("$temp/YumeCream.dll")
        $hostInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo("$temp/YumeCream.exe")
        if ($assembly.Name -cne 'YumeCream' -or $assembly.Version.ToString() -cne "$version.0" -or
            $hostInfo.ProductName -cne 'YumeCream' -or $hostInfo.FileVersion -cne "$version.0") {
            throw 'Wrong Public application host or assembly version.'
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
        foreach ($relative in $payload) { [IO.File]::Delete((Join-Path $temp $relative)) }
        [IO.Directory]::Delete("$temp/licenses")
        [IO.Directory]::Delete($temp)
    }
} finally {
    foreach ($archive in $archives.Values) { $archive.Dispose() }
    Pop-Location
}

# The installation test separately compares extracted file bytes and exercises playback.
$installer = Join-Path $OutputDir $setup
$info = [Diagnostics.FileVersionInfo]::GetVersionInfo($installer)
if ($info.ProductName -cne 'YumeCream' -or $info.ProductVersion -cne $version) { throw 'Installer version mismatch.' }
$expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($relative in $payload) { [void]$expected.Add('$R1\' + $relative.Replace('/','\')) }
foreach ($plugin in 'modern-wizard.bmp','nsDialogs.dll','System.dll') { [void]$expected.Add('$PLUGINSDIR\' + $plugin) }
$listing = & 7z.exe l -slt -ba $installer
if ($LASTEXITCODE) { throw 'Failed to list NSIS files.' }
$seenUninstaller = $false
foreach ($line in $listing) {
    if (!$line.StartsWith('Path = ')) { continue }
    # WriteUninstaller can appear as one additional entry in newer 7-Zip listings.
    if ($line -ceq 'Path = $R1\Uninstall.exe' -and !$seenUninstaller) {
        $seenUninstaller = $true
        continue
    }
    if (!$expected.Remove($line.Substring(7))) { throw "Unexpected NSIS entry: $line" }
}
if ($expected.Count) { throw "Missing NSIS entries: $($expected -join ', ')" }
foreach ($name in $packages) {
    & 7z.exe t -bd (Join-Path $OutputDir $name) | Out-Null
    if ($LASTEXITCODE) { throw "Unreadable package: $name" }
}
Write-Host 'Verified Public package inventory, database, dependencies and setup support.'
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
Assert-ReleaseFiles
if (Compare-Object $hashes @(Get-ReleaseHashes) -CaseSensitive) { throw 'Release files changed during validation.' }
$checksum = Join-Path $OutputDir $sums
$pending = $checksum + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
try {
    [IO.File]::WriteAllLines($pending, [string[]]$hashes)
    [IO.File]::Move($pending, $checksum, $true)
} finally {
    [IO.File]::Delete($pending)
}
Assert-ReleaseFiles
$hashes
