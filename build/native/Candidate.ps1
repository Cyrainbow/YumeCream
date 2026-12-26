#requires -Version 7.0
# Local application assembly after core.py has staged the libraries. No installer or upload.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CoreDir,
    [Parameter(Mandatory)][string]$OutputDir,
    [string]$Dotnet,
    [switch]$EmbedMiSans = $true
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$CoreDir = (Resolve-Path -LiteralPath $CoreDir).Path
$out = [IO.Path]::GetFullPath($OutputDir, $PWD.Path)
if (Test-Path -LiteralPath $out) {throw '请选择一个新的测试目录，避免覆盖已有版本和资料。'}
. (Join-Path $PSScriptRoot 'Payload.ps1')
$native=Get-YumeCreamCorePayload -CoreDir $CoreDir
if (!$Dotnet) {
    $Dotnet = Join-Path $root '.tools/dotnet/dotnet.exe'
    if (!(Test-Path -LiteralPath $Dotnet)) { $Dotnet = (Get-Command dotnet.exe -CommandType Application).Source }
}
$Dotnet = (Resolve-Path -LiteralPath $Dotnet).Path
$build = Join-Path $root ('.work/native-app-' + [guid]::NewGuid().ToString('N'))
$fonts = if ($EmbedMiSans) { 'true' } else { 'false' }
Push-Location -LiteralPath $root
try {
    if ($EmbedMiSans) { & ./build/get-misans.ps1 }
    $project = 'src/AnimeDesk.csproj'
    $props = @('-p:PublicEdition=false', '-p:UseExternalCore=true', "-p:UseMiSans=$fonts", '-p:SelfContained=false',
               '-p:NuGetAudit=false', '--artifacts-path', $build, '-r', 'win-x64')
    & $Dotnet restore $project --locked-mode --packages .work/packages @props
    if ($LASTEXITCODE) {throw 'Restore failed'}
    & $Dotnet publish $project -c Release --no-restore @props -o $out
    if ($LASTEXITCODE) {throw 'Publish failed'}
    foreach ($name in @('coreclr.dll', 'libmpv-2.dll', 'PresentationNative_cor3.dll', 'D3DCompiler_47_cor3.dll')) {
        if (Test-Path -LiteralPath (Join-Path $out $name)) {throw "Unexpected application dependency: $name"}
    }
    Copy-YumeCreamCorePayload -Payload $native -Destination $out
    $licenses = [IO.Directory]::CreateDirectory((Join-Path $out 'licenses')).FullName
    Copy-Item -LiteralPath licenses/efcore-MIT.txt, licenses/Apache-2.0.txt -Destination $licenses
    Copy-Item -LiteralPath LICENSE -Destination $out
    $fontNote = 'Uses installed Windows fonts only. No embedded MiSans.'
    if ($EmbedMiSans) {
        Copy-Item -LiteralPath licenses/MiSans-Agreement.pdf -Destination $licenses
        $fontNote = 'MiSans 4.009. Copyright © 2020-2025 Beijing Xiaomi Mobile Software Co.,Ltd. All Rights Reserved. See licenses/MiSans-Agreement.pdf.'
    }
    . ./build/MiSans.Resources.ps1
    Assert-YumeCreamFontResources -Directory $out -Embedded $EmbedMiSans.IsPresent
    @"
YumeCream | Local test build only. Do not distribute.
Uses the installed .NET 10 Windows Desktop Runtime x64. No runtime included.
Application code GPL-3.0-only. See LICENSE. No warranty.
Microsoft.Data.Sqlite 10.0.16, © Microsoft Corporation, MIT.
SQLitePCLRaw 2.1.14, Copyright 2014–2024 SourceGear, LLC, Apache-2.0.
SQLite engine public domain. See licenses and the native manifest.
$fontNote
"@ | Set-Content -LiteralPath (Join-Path $out 'THIRD-PARTY.txt') -Encoding utf8
    # Separate library and portable settings. Never copy a user profile into this build.
    [IO.File]::WriteAllText((Join-Path $out 'portable.flag'), '')
    Write-Output "Private test build: $out"
} finally { Pop-Location }
