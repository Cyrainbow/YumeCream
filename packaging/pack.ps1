#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $PublishDir = (Join-Path $PSScriptRoot '../artifacts/publish'),
    [string] $CoreDir = (Join-Path $PSScriptRoot '../artifacts/local-core'),
    [string] $OutputDir = (Join-Path $PSScriptRoot '../dist'),
    [ValidatePattern('^\d+\.\d+\.\d+$')][string] $Version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../src/AnimeDesk.csproj'))).Project.PropertyGroup[0].Version,
    [string] $MakeNsis = (Join-Path $PSScriptRoot '../.tools/nsis/nsis-3.13/Bin/makensis.exe'),
    [switch] $ValidateOnly,
    [switch] $Lean,
    [switch] $Public
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$inputDirectory = Get-Item -LiteralPath $PublishDir
if (!$inputDirectory.PSIsContainer -or $inputDirectory.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
    throw 'PublishDir must be a regular directory.'
}
$PublishDir = $inputDirectory.FullName
if ($Public) {
    $Lean=$true
    $native=@{}
} else {
    . (Join-Path $root 'build/native/Payload.ps1')
    $native=Get-YumeCreamCorePayload -CoreDir $CoreDir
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
$required = 'YumeCream.exe','YumeCream.dll','YumeCream.deps.json','YumeCream.runtimeconfig.json','e_sqlite3.dll'
if (!$Public) { $required += 'libmpv-2.dll' }
$required += @($native.Keys)
$locales = 'cs','de','es','fr','it','ja','ko','pl','pt-BR','ru','tr','zh-Hans','zh-Hant'
$docs = 'README.md','USAGE.md','THIRD-PARTY.md','LICENSE','LICENSE-AUDIT.md'
$agreement = 'licenses\MiSans-Agreement.pdf'
$required += $docs
if ($Lean) {
    # Only the application and the five SQLite binaries accompany the verified native core.
    $leanBinaries = 'YumeCream.exe','YumeCream.dll','e_sqlite3.dll','Microsoft.Data.Sqlite.dll',
                    'SQLitePCLRaw.batteries_v2.dll','SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.e_sqlite3.dll'
    $required += $leanBinaries
    $excludedRuntime = 'coreclr.dll','Microsoft.DiaSymReader.Native.amd64.dll','PresentationNative_cor3.dll',
                       'vcruntime140_cor3.dll','wpfgfx_cor3.dll','D3DCompiler_47_cor3.dll'
} else {
    $required += $agreement,'coreclr.dll','PresentationFramework.dll'
}
$licenseFiles = @(Get-ChildItem -LiteralPath (Join-Path $root 'licenses') -File -Filter '*.txt' | ForEach-Object { 'licenses\' + $_.Name })
$required += $licenseFiles
$files = [Collections.Generic.List[string]]::new()
foreach ($item in Get-ChildItem -LiteralPath $PublishDir -Recurse -Force) {
    $relative = [IO.Path]::GetRelativePath($PublishDir,$item.FullName)
    if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "Link in publish directory: $relative" }
    if ($relative.IndexOfAny([char[]]('$' + [char]10 + [char]13)) -ge 0) { throw "Unexpected path: $relative" }
    if ($Lean -and ($item.Name -in $excludedRuntime -or $relative -eq $agreement)) {
        throw "Unexpected bundled dependency in Lean build: $relative"
    }
    if ($item.PSIsContainer) {
        if ($relative -notin $locales -and !$noticeDirs.Contains($relative)) { throw "Unexpected publish directory: $relative" }
    } elseif ($item.Extension -ine '.pdb') {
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
if ($Lean) {
    $config = Get-Content -Raw -LiteralPath (Join-Path $PublishDir 'YumeCream.runtimeconfig.json') | ConvertFrom-Json -AsHashtable
    $runtime = $config.runtimeOptions
    if ($runtime.tfm -ne 'net10.0' -or $runtime.includedFrameworks -or $runtime.frameworks.Count -ne 2 -or
        $deps.libraries.Keys -match '^runtimepack\.' -or $deps.targets[$target].Keys -match '^runtimepack\.') {
        throw 'Lean requires framework-dependent .NET 10 output without bundled runtime packs.'
    }
    foreach ($framework in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') {
        if (@($runtime.frameworks | Where-Object { $_.name -eq $framework -and $_.version -match '^10\.0\.\d+$' }).Count -ne 1) {
            throw "Missing external .NET 10 framework: $framework"
        }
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
    if ($relative -eq $agreement) {
        # Checked with the embedded font resources before either package is created.
        continue
    }
    if (($relative -in $docs -or $relative -in $licenseFiles) -and
        (Get-FileHash -LiteralPath $path).Hash -ne (Get-FileHash -LiteralPath (Join-Path $root $relative)).Hash) {
        throw "Mismatched notice or documentation: $relative"
    }
    if ($relative -in $docs -or $relative -in $licenseFiles -or $relative -in 'YumeCream.deps.json','YumeCream.runtimeconfig.json') {
        $contents = Get-Content -Raw -LiteralPath $path
        if ($contents -match $profilePattern -or $contents -match '\x00') { throw "Unexpected contents in publish documentation or configuration: $relative" }
        continue
    }
    if ($Lean -and $relative -notin $leanBinaries) { throw "Unexpected Lean file: $relative" }
    $folder = [IO.Path]::GetDirectoryName($relative)
    $name = [IO.Path]::GetFileName($relative)
    $resource = $folder -in $locales -and $name.EndsWith('.resources.dll',[StringComparison]::OrdinalIgnoreCase) -and
        $binaries.Contains($name.Substring(0,$name.Length-'.resources.dll'.Length)+'.dll')
    if (!$binaries.Contains($relative) -and !$resource) { throw "Unexpected publish file: $relative" }
    $binary = [IO.File]::OpenRead($path)
    try {
        if ($binary.ReadByte() -ne 77 -or $binary.ReadByte() -ne 90) { throw "Invalid Windows binary: $relative" }
    } finally { $binary.Dispose() }
}
& (Join-Path $root 'build/LicenseCheck.ps1') -PublishDir $PublishDir -Lean:$Lean
. (Join-Path $root 'build/MiSans.Resources.ps1')
Assert-YumeCreamFontResources -Directory $PublishDir -Embedded (!$Lean)
if ($ValidateOnly) {
    Write-Output "Validated $($files.Count) files in the win-x64 publish directory."
    return
}

$MakeNsis = (Get-Item -LiteralPath $MakeNsis).FullName
$work = Join-Path $root ('.work/packaging/build-' + [guid]::NewGuid().ToString('N'))
$bundle = Join-Path $work 'YumeCream'
$OutputDir = [IO.Path]::GetFullPath($OutputDir,$PWD.Path)
if ($OutputDir.StartsWith($PublishDir, [StringComparison]::OrdinalIgnoreCase)) {throw 'Choose an output folder outside the publish directory.'}
$null = New-Item -Path $OutputDir -ItemType Directory -Force
$null = New-Item -Path $bundle -ItemType Directory -Force
try {
    foreach ($relative in $files) {
        $target = Join-Path $bundle $relative
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy((Join-Path $PublishDir $relative),$target)
    }
    $copying = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $MakeNsis) '..\COPYING'))
    if (Test-Path -LiteralPath $copying) {
        [IO.File]::Copy($copying,(Join-Path $bundle 'NSIS-COPYING.txt'),$true)
        if (-not $files.Contains('NSIS-COPYING.txt')) { $files.Add('NSIS-COPYING.txt') }
    }
    # Derive a literal uninstall manifest. No recursive deletion of user-controlled folders.
    $uninstall = [Collections.Generic.List[string]]::new()
    foreach ($relative in $files) { $uninstall.Add(('Delete "$INSTDIR\' + $relative + '"')) }
    $dirs = Get-ChildItem -LiteralPath $bundle -Recurse -Directory | Sort-Object {$_.FullName.Length} -Descending
    foreach ($folder in $dirs) { $uninstall.Add(('RMDir "$INSTDIR\' + [IO.Path]::GetRelativePath($bundle,$folder.FullName) + '"')) }
    $uninstall | Set-Content -LiteralPath (Join-Path $work 'files.nsh') -Encoding utf8BOM
    # Build the wizard art and verify that the setup icon and app icon agree.
    $icon=Join-Path $work 'YumeCream.ico'
    & (Join-Path $root 'build/icon.ps1') -Destination $icon -WizardDir $work
    if ((Get-FileHash -LiteralPath $icon).Hash -ne (Get-FileHash -LiteralPath (Join-Path $root 'src/Art/YumeCream.ico')).Hash) {
        throw 'Rebuild src/Art/YumeCream.ico with build/icon.ps1 before publishing.'
    }
    $prefix = "YumeCream-$Version"
    $defines = @()
    if ($Public) { $prefix += '-Public'; $defines += '/DLEAN','/DPUBLIC_EDITION' }
    elseif ($Lean) { $prefix += '-Lean'; $defines += '/DLEAN' }
    $setupName = "$prefix-Setup.exe"
    $portableName = "$prefix-Portable.zip"
    $setup = Join-Path $work $setupName
    $check = Join-Path $root 'tests/IconChecks.ps1'
    & $MakeNsis /V2 /INPUTCHARSET UTF8 @defines "/DVERSION=$Version" "/DBUILD=$work" "/DSETUP=$setup" "/DICONCHECK=$check" "/DPWSH=$PSHOME\pwsh.exe" (Join-Path $PSScriptRoot 'AnimeDesk.nsi')
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $setup)){ throw "Installer compiler failed ($LASTEXITCODE)" }
    & $check -Exe (Join-Path $bundle 'YumeCream.exe') -Setup $setup -Ico $icon
    [IO.File]::WriteAllBytes((Join-Path $bundle 'portable.flag'),[byte[]]@())
    $portable = Join-Path $work $portableName
    [IO.Compression.ZipFile]::CreateFromDirectory($bundle,$portable,[IO.Compression.CompressionLevel]::Fastest,$true,[Text.Encoding]::UTF8)
    $zip = [IO.Compression.ZipFile]::OpenRead($portable)
    try {
        if ($zip.Entries.Count -ne ($files.Count+1) -or !$zip.GetEntry('YumeCream/portable.flag') -or !$zip.GetEntry('YumeCream/YumeCream.exe')) {throw 'Portable archive contents did not match the publish manifest.'}
    } finally { $zip.Dispose() }
    foreach($name in $setupName,$portableName) {
        $dest=Join-Path $OutputDir $name
        [IO.File]::Move((Join-Path $work $name),$dest,$true)
        Get-FileHash -LiteralPath $dest -Algorithm SHA256 | Format-List
    }
} finally {
    # This private staging folder is generated once above. Do not touch the input or output trees.
    $expected = [IO.Path]::GetFullPath((Join-Path $root '.work\packaging')) + '\'
    if ($work.StartsWith($expected,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($work) -match '^build-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
