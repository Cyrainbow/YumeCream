#requires -Version 7.0
# Negative checks operate on private copies only. Never run setup or application code.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageDir,
      [string]$CoreDir = (Join-Path $PSScriptRoot '../artifacts/local-core'))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -Raw -LiteralPath "$root/src/AnimeDesk.csproj")).Project.PropertyGroup[0].Version
$prefix = "YumeCream-$version"
$setup = (Get-Item -LiteralPath "$PackageDir/$prefix-Setup.exe").FullName
$portable = (Get-Item -LiteralPath "$PackageDir/$prefix-Portable.zip").FullName
. "$root/build/InstallerPayload.ps1"
$workspace = [IO.Directory]::CreateDirectory("$root/.work").FullName
$leaf = 'release-test-' + [guid]::NewGuid().ToString('N')
$stage = (New-Item -ItemType Directory -Path (Join-Path $workspace $leaf)).FullName
$output = [IO.Directory]::CreateDirectory("$stage/output").FullName
$publish = "$stage/YumeCream"
$pack = "$root/packaging/pack.ps1"
$assets = "$root/build/PublicAssets.ps1"
function Test-Rejection([string]$Label,[string]$Reason,[scriptblock]$Action) {
    try { & $Action *> "$stage/rejection.log" }
    catch {
        if ($_.Exception.Message -notmatch $Reason) { throw }
        Write-Host "PASS refused $Label"
        return
    }
    throw "Accepted $Label"
}
function Test-Publish { & $pack -PublishDir $publish -CoreDir $CoreDir -ValidateOnly }
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($portable,$stage)
    foreach ($name in 'portable.flag','NSIS-COPYING.txt') {
        [IO.File]::Move("$publish/$name","$stage/$name")
    }
    Test-Publish
    Assert-YumeCreamInstaller -Installer $setup -Portable $portable -Version $version
    foreach ($name in 'unknown.dll','MiSans-Regular.ttf','poster.png','licenses/extra.txt','portable.flag') {
        [IO.File]::WriteAllBytes("$publish/$name",[byte[]]@(1))
        Test-Rejection $name 'Unexpected publish file' { Test-Publish }
        [IO.File]::Delete("$publish/$name")
    }
    foreach ($name in 'libmpv-2.dll','e_sqlite3.dll','licenses/SourceHanSans-OFL.txt') {
        [IO.File]::Move("$publish/$name","$stage/clean")
        Test-Rejection "missing $name" 'Missing required' { Test-Publish }
        [IO.File]::WriteAllBytes("$publish/$name",[byte[]]@(77,90,0))
        Test-Rejection "changed $name" 'Wrong native|database|Mismatched notice' { Test-Publish }
        [IO.File]::Move("$stage/clean","$publish/$name",$true)
    }
    foreach ($part in 'exe','dll','deps.json','runtimeconfig.json') {
        $name = "YumeCream.Mini.$part"
        [IO.File]::Move("$publish/$name","$stage/clean")
        try {
            Test-Rejection "missing $name" 'Missing required' { Test-Publish }
            if ($part -in 'exe','deps.json') {
                [IO.File]::Copy("$publish/YumeCream.$part","$publish/$name")
                Test-Rejection "main application substituted for $name" 'Unexpected application host|Wrong application version' { Test-Publish }
            }
        } finally {
            [IO.File]::Move("$stage/clean","$publish/$name",$true)
        }
    }
    # The ZIP remains structurally valid but one of the two package payloads changed.
    $changed = Join-Path $stage 'changed.zip'
    [IO.File]::Copy($portable,$changed)
    $zip = [IO.Compression.ZipFile]::Open($changed,[IO.Compression.ZipArchiveMode]::Update)
    try {
        $entry = $zip.GetEntry('YumeCream/README.md').Open()
        try { $entry.WriteByte(0) } finally { $entry.Dispose() }
    } finally { $zip.Dispose() }
    Test-Rejection 'different installer and portable bytes' 'Installer bytes differ' {
        Assert-YumeCreamInstaller -Installer $setup -Portable $changed -Version $version
    }
    Test-Rejection 'legacy edition folder' 'legacy edition' {
        & $pack -PublishDir $publish -CoreDir $CoreDir -OutputDir "$stage/Personal-$version"
    }
    Test-Rejection 'another version folder' 'another version' {
        & $pack -PublishDir $publish -CoreDir $CoreDir -OutputDir "$stage/Release-0.0.0"
    }
    $required = "$prefix-Setup.exe","$prefix-Portable.zip","$prefix-Source.zip","$prefix-CoreSources.zip","$prefix-DatabaseSources.zip"
    foreach ($name in $required) { [IO.File]::WriteAllBytes("$output/$name",[byte[]]@(1)) }
    Test-Rejection 'mixed output directory' 'fresh empty' {
        & $pack -PublishDir $publish -CoreDir $CoreDir -OutputDir $output
    }
    foreach ($name in $required[2..4]) {
        [IO.File]::Move("$output/$name","$stage/absent")
        Test-Rejection "missing $name" 'Missing release file' {
            & $assets -OutputDir $output -CoreDir $CoreDir -CreateChecksums
        }
        [IO.File]::Move("$stage/absent","$output/$name")
    }
    Test-Rejection 'missing release checksums' 'Missing release file' { & $assets -OutputDir $output -CoreDir $CoreDir }
    if (Test-Path -LiteralPath "$output/SHA256SUMS.txt") { throw 'Failed checks generated release hashes.' }
    [IO.File]::WriteAllText("$output/SHA256SUMS.txt",'original')
    Test-Rejection 'mismatched checksums' 'Checksums do not match' { & $assets -OutputDir $output -CoreDir $CoreDir }
    Test-Rejection 'overwriting checksums' 'Unexpected item' {
        & $assets -OutputDir $output -CoreDir $CoreDir -CreateChecksums
    }
    if ([IO.File]::ReadAllText("$output/SHA256SUMS.txt") -cne 'original') { throw 'Replaced existing checksum file.' }
} finally {
    $dir = Get-Item -LiteralPath $stage -Force
    if ($dir.FullName -ceq (Join-Path $workspace $leaf) -and $leaf -cmatch '^release-test-[a-f0-9]{32}$' -and
        !$dir.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
