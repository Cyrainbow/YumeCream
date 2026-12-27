#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $PublishDir = (Join-Path $PSScriptRoot '../artifacts/publish'),
    [string] $CoreDir = (Join-Path $PSScriptRoot '../artifacts/local-core'),
    [string] $OutputDir,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string] $Version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../src/AnimeDesk.csproj'))).Project.PropertyGroup[0].Version,
    [string] $MakeNsis = (Join-Path $PSScriptRoot '../.tools/nsis/nsis-3.13/Bin/makensis.exe'),
    [switch] $ValidateOnly
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ($Version -cne ([xml](Get-Content -Raw -LiteralPath "$root/src/AnimeDesk.csproj")).Project.PropertyGroup[0].Version) {
    throw 'This package must use the current project version.'
}
if (!$ValidateOnly) {
    if (!$OutputDir) { $OutputDir = Join-Path $root "artifacts/Candidate-$Version" }
    $OutputDir = [IO.Path]::GetFullPath($OutputDir,$PWD.Path)
    . "$root/build/InstallerPayload.ps1"
    Assert-YumeCreamCandidateDirectory $OutputDir $Version
    if ((Test-Path -LiteralPath $OutputDir) -and (Get-ChildItem -LiteralPath $OutputDir -Force | Select-Object -First 1)) {
        throw 'Use a fresh empty candidate directory. Mixing versions or replacing previous packages is not allowed.'
    }
}
$inputDirectory = Get-Item -LiteralPath $PublishDir
if (!$inputDirectory.PSIsContainer -or $inputDirectory.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
    throw 'PublishDir must be a regular directory.'
}
$PublishDir = $inputDirectory.FullName
. (Join-Path $root 'build/native/Payload.ps1')
$native=Get-YumeCreamCorePayload -CoreDir $CoreDir
$coreDlls = @($native.Keys | Where-Object { $_ -like '*.dll' })
if ($coreDlls.Count -ne 35 -or 'libmpv-2.dll' -notin $coreDlls -or !$native.ContainsKey('licenses\native-manifest.json')) {
    throw 'Expected the complete local playback core and manifest.'
}
$noticeDirs = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
[void]$noticeDirs.Add('licenses')
foreach ($relative in $native.Keys) {
    $parent = [IO.Path]::GetDirectoryName($relative)
    while ($parent) {
        [void]$noticeDirs.Add($parent)
        $parent = [IO.Path]::GetDirectoryName($parent)
    }
}
$appBinaries = 'YumeCream.exe','YumeCream.dll','e_sqlite3.dll','Microsoft.Data.Sqlite.dll',
               'SQLitePCLRaw.batteries_v2.dll','SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.e_sqlite3.dll'
$configs = 'YumeCream.deps.json','YumeCream.runtimeconfig.json'
$docs = 'README.md','USAGE.md','THIRD-PARTY.md','LICENSE','LICENSE-AUDIT.md'
$licenseFiles = @(Get-ChildItem -LiteralPath (Join-Path $root 'licenses') -File -Filter '*.txt' | ForEach-Object { 'licenses\' + $_.Name })
$required = $appBinaries + $configs + $docs + $licenseFiles + @($native.Keys)
$files = [Collections.Generic.List[string]]::new()
foreach ($item in Get-ChildItem -LiteralPath $PublishDir -Recurse -Force) {
    $relative = [IO.Path]::GetRelativePath($PublishDir,$item.FullName)
    if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "Link in publish directory: $relative" }
    if ($relative.IndexOfAny([char[]]('$' + [char]10 + [char]13)) -ge 0) { throw "Unexpected path: $relative" }
    if ($item.PSIsContainer) {
        if (!$noticeDirs.Contains($relative)) { throw "Unexpected publish directory: $relative" }
    } else {
        if ($relative -cnotin $required) { throw "Unexpected publish file: $relative" }
        $files.Add($relative)
    }
}
foreach ($file in $required) {
    if ($file -notin $files) { throw "Missing required win-x64 file: $file" }
}

# Managed runtime and apphost. Native files are independently pinned above.
$deps = Get-Content -Raw -LiteralPath (Join-Path $PublishDir 'YumeCream.deps.json') | ConvertFrom-Json -AsHashtable
$target = $deps.runtimeTarget.name
if ($target -isnot [string] -or !$target.EndsWith('/win-x64') -or !$deps.targets[$target]) {
    throw 'YumeCream.deps.json does not declare a win-x64 runtime target.'
}
if (!$deps.targets[$target].Contains("YumeCream/$Version")) { throw 'Application version does not match package version.' }
$config = Get-Content -Raw -LiteralPath (Join-Path $PublishDir 'YumeCream.runtimeconfig.json') | ConvertFrom-Json -AsHashtable
$runtime = $config.runtimeOptions
if ($runtime.tfm -ne 'net10.0' -or $runtime.includedFrameworks -or $runtime.frameworks.Count -ne 2 -or
    $deps.libraries.Keys -match '^runtimepack\.' -or $deps.targets[$target].Keys -match '^runtimepack\.') {
    throw 'Use framework-dependent .NET 10 output without bundled runtime packs.'
}
foreach ($framework in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') {
    if (@($runtime.frameworks | Where-Object { $_.name -eq $framework -and $_.version -match '^10\.0\.\d+$' }).Count -ne 1) {
        throw "Missing external .NET 10 framework: $framework"
    }
}
$binaries = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$null = $binaries.Add('YumeCream.exe')
foreach ($library in $deps.targets[$target].Values) {
    foreach ($kind in 'runtime','native') {
        if (!$library[$kind]) { continue }
        foreach ($asset in $library[$kind].Keys) {
            $name = [IO.Path]::GetFileName($asset)
            if ([IO.Path]::GetExtension($name) -in '.dll','.exe') { $null = $binaries.Add($name) }
        }
    }
}
$profilePattern = '(?i)(?:[A-Z]:[\\/]+(?:Users|Documents and Settings)[\\/]+|/(?:Users|home)/)'
foreach ($relative in $files) {
    $path = Join-Path $PublishDir $relative
    if ($native.ContainsKey($relative)) {
        if ((Get-FileHash -LiteralPath $path).Hash -ne $native[$relative].Hash) { throw "Wrong native payload: $relative" }
        continue
    }
    if (($relative -in $docs -or $relative -in $licenseFiles) -and
        (Get-FileHash -LiteralPath $path).Hash -ne (Get-FileHash -LiteralPath (Join-Path $root $relative)).Hash) {
        throw "Mismatched notice or documentation: $relative"
    }
    if ($relative -in $docs -or $relative -in $licenseFiles -or $relative -in $configs) {
        $contents = Get-Content -Raw -LiteralPath $path
        if ($contents -match $profilePattern -or $contents -match '\x00') { throw "Unexpected contents in publish documentation or configuration: $relative" }
        continue
    }
    if (!$binaries.Contains($relative)) { throw "Application dependency missing from deps.json: $relative" }
    $binary = [IO.File]::OpenRead($path)
    try {
        if ($binary.ReadByte() -ne 77 -or $binary.ReadByte() -ne 90) { throw "Invalid Windows binary: $relative" }
    } finally { $binary.Dispose() }
}
& (Join-Path $root 'build/LicenseCheck.ps1') -PublishDir $PublishDir
. (Join-Path $root 'build/MiSans.Resources.ps1')
Assert-YumeCreamFontResources -Directory $PublishDir -Embedded $false

# Verify the actual assembly without loading it. The runtime trust anchor must
# describe these exact 35 DLLs, even when two local builds share a version.
$app = [IO.File]::OpenRead((Join-Path $PublishDir 'YumeCream.dll'))
try {
    $pe = [Reflection.PortableExecutable.PEReader]::new($app)
    $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    if ($metadata.GetAssemblyDefinition().Version.ToString(3) -ne $Version) { throw 'Wrong application assembly version.' }
    $section = $pe.GetSectionData($pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress)
    $found = $false
    foreach ($handle in $metadata.ManifestResources) {
        $resource = $metadata.GetManifestResource($handle)
        $name = $metadata.GetString($resource.Name)
        if ($name -ceq 'YumeCream.g.resources') { continue }
        if ($found -or $name -cne 'YumeCream.PlaybackManifest' -or !$resource.Implementation.IsNil) {
            throw "Unexpected embedded resource: $name"
        }
        $found = $true
        $blob = $section.GetReader()
        $blob.Offset = $resource.Offset
        $length = $blob.ReadInt32()
        $manifest = $native['licenses\native-manifest.json']
        if ($length -ne (Get-Item -LiteralPath $manifest.Path).Length -or
            [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($blob.ReadBytes($length))) -ne $manifest.Hash) {
            throw 'Embedded playback manifest does not match the selected native core.'
        }
    }
    if (!$found) { throw 'Missing embedded playback manifest.' }
} finally {
    if ($pe) { $pe.Dispose() }
    $app.Dispose()
}
if ($ValidateOnly) {
    Write-Output "Validated $($files.Count) files in the win-x64 publish directory."
    return
}

$MakeNsis = (Get-Item -LiteralPath $MakeNsis).FullName
$tools = Join-Path (Split-Path -Parent $MakeNsis) '..'
if ((Get-FileHash -LiteralPath $MakeNsis).Hash -ne '65343C225EC88393CC4453B0963CAF63F763F42F48CB55736D51893FF2E29D4A' -or
    (Get-FileHash -LiteralPath "$tools/Stubs/zlib-x86-unicode").Hash -ne '577BEEBF93003432C0104641D8A7E49CA8366253EECE062DD5BEC8AD2AD87A09') {
    throw 'Use the verified NSIS 3.13 toolchain from build/PrepareNsis.ps1.'
}
$work = Join-Path $root ('.work/packaging/build-' + [guid]::NewGuid().ToString('N'))
$bundle = Join-Path $work 'YumeCream'
if ($OutputDir.StartsWith($PublishDir, [StringComparison]::OrdinalIgnoreCase)) {throw 'Choose an output folder outside the publish directory.'}
$null = New-Item -Path $OutputDir -ItemType Directory -Force
$null = New-Item -Path $bundle -ItemType Directory -Force
try {
    foreach ($relative in $files) {
        $target = Join-Path $bundle $relative
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy((Join-Path $PublishDir $relative),$target)
    }
    $copying = [IO.Path]::GetFullPath((Join-Path $tools 'COPYING'))
    if ((Get-FileHash -LiteralPath $copying).Hash -ne (Get-FileHash -LiteralPath (Join-Path $bundle 'licenses/nsis-COPYING.txt')).Hash) {
        throw 'NSIS notice does not match the selected compiler.'
    }
    [IO.File]::Copy($copying,(Join-Path $bundle 'NSIS-COPYING.txt'),$false)
    $files.Add('NSIS-COPYING.txt')
    # Derive a literal uninstall manifest. No recursive deletion of user-controlled folders.
    $uninstall = [Collections.Generic.List[string]]::new()
    foreach ($relative in $files) { $uninstall.Add(('Delete "$INSTDIR\' + $relative + '"')) }
    $dirs = Get-ChildItem -LiteralPath $bundle -Recurse -Directory | Sort-Object {$_.FullName.Length} -Descending
    foreach ($folder in $dirs) { $uninstall.Add(('RMDir "$INSTDIR\' + [IO.Path]::GetRelativePath($bundle,$folder.FullName) + '"')) }
    $uninstall | Set-Content -LiteralPath (Join-Path $work 'files.nsh') -Encoding utf8BOM
    # Inspect every parent before file cleanup. A junction in an old notice
    # tree must not redirect any Delete instruction to another directory.
    $checks = @('!insertmacro CheckInstallFolder "$INSTDIR"')
    foreach ($folder in ($dirs | Sort-Object { $_.FullName.Length })) {
        $checks += '!insertmacro CheckInstallFolder "$INSTDIR\' + [IO.Path]::GetRelativePath($bundle,$folder.FullName) + '"'
    }
    $checks | Set-Content -LiteralPath (Join-Path $work 'folders.nsh') -Encoding utf8BOM
    # Installations without a core manifest may still contain manually copied
    # libraries. Refuse the upgrade before any of those files are overwritten.
    $coreDlls | ForEach-Object { 'IfFileExists "$INSTDIR\' + $_ + '" unownedCore 0' } |
        Set-Content -LiteralPath (Join-Path $work 'core.nsh') -Encoding utf8BOM
    # Build the wizard art and verify that the setup icon and app icon agree.
    $icon=Join-Path $work 'YumeCream.ico'
    & (Join-Path $root 'build/icon.ps1') -Destination $icon -WizardDir $work
    if ((Get-FileHash -LiteralPath $icon).Hash -ne (Get-FileHash -LiteralPath (Join-Path $root 'src/Art/YumeCream.ico')).Hash) {
        throw 'Rebuild src/Art/YumeCream.ico with build/icon.ps1 before publishing.'
    }
    $prefix = "YumeCream-$Version"
    $setupName = "$prefix-Setup.exe"
    $portableName = "$prefix-Portable.zip"
    $setup = Join-Path $work $setupName
    $check = Join-Path $root 'tests/IconChecks.ps1'
    & $MakeNsis /V2 /INPUTCHARSET UTF8 "/DVERSION=$Version" "/DBUILD=$work" "/DSETUP=$setup" "/DICONCHECK=$check" "/DPWSH=$PSHOME\pwsh.exe" (Join-Path $PSScriptRoot 'AnimeDesk.nsi')
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $setup)){ throw "Installer compiler failed ($LASTEXITCODE)" }
    & $check -Exe (Join-Path $bundle 'YumeCream.exe') -Setup $setup -Ico $icon
    [IO.File]::WriteAllBytes((Join-Path $bundle 'portable.flag'),[byte[]]@())
    $portable = Join-Path $work $portableName
    [IO.Compression.ZipFile]::CreateFromDirectory($bundle,$portable,[IO.Compression.CompressionLevel]::Fastest,$true,[Text.Encoding]::UTF8)
    $zip = [IO.Compression.ZipFile]::OpenRead($portable)
    try {
        if ($zip.Entries.Count -ne ($files.Count+1) -or !$zip.GetEntry('YumeCream/portable.flag') -or !$zip.GetEntry('YumeCream/YumeCream.exe')) {throw 'Portable archive contents did not match the publish manifest.'}
    } finally { $zip.Dispose() }
    Assert-YumeCreamInstaller -Installer $setup -Portable $portable -Version $Version
    foreach($name in $setupName,$portableName) {
        $dest=Join-Path $OutputDir $name
        [IO.File]::Move((Join-Path $work $name),$dest,$false)
        Get-FileHash -LiteralPath $dest -Algorithm SHA256 | Format-List
    }
} finally {
    # This private staging folder is generated once above. Do not touch the input or output trees.
    $expected = [IO.Path]::GetFullPath((Join-Path $root '.work\packaging')) + '\'
    if ($work.StartsWith($expected,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($work) -match '^build-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
