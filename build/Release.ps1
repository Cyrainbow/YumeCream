#requires -Version 7.0
[CmdletBinding()]
param([string] $Dotnet, [string] $MakeNsis,
      [string] $CoreDir = (Join-Path $PSScriptRoot '../artifacts/local-core'), [string] $OutputDir)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if (!$Dotnet) {
    $Dotnet=Join-Path $root '.tools/dotnet/dotnet.exe'
    if (!(Test-Path -LiteralPath $Dotnet)) { $Dotnet=(Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source }
}
$Dotnet=(Resolve-Path -LiteralPath $Dotnet).Path
$CoreDir=(Resolve-Path -LiteralPath $CoreDir).Path
if ($OutputDir) { $OutputDir=[IO.Path]::GetFullPath($OutputDir,$PWD.Path) }
. (Join-Path $root 'build/native/Payload.ps1')
$native=Get-YumeCreamCorePayload -CoreDir $CoreDir
Push-Location -LiteralPath $root
try {
    & ./build/get-misans.ps1
    $version=([xml](Get-Content -Raw -LiteralPath 'src/AnimeDesk.csproj')).Project.PropertyGroup[0].Version
    $out=Join-Path $root ('artifacts/publish-'+[guid]::NewGuid().ToString('N'))
    # Incremental WPF builds can retain a generated XAML helper from a prior
    # configuration. Keep intermediate files private to this release.
    $build=Join-Path $root ('.work/release-'+[guid]::NewGuid().ToString('N'))
    $props=@('-p:UseExternalCore=true','-p:UseMiSans=true','-p:SelfContained=true','-p:Verification=false','--artifacts-path',$build,'-r','win-x64')
    & $Dotnet restore src/AnimeDesk.csproj --locked-mode --packages .work/packages @props
    if ($LASTEXITCODE) {throw 'Package restore failed'}
    & $Dotnet publish src/AnimeDesk.csproj -c Release --no-restore @props -o $out
    if ($LASTEXITCODE) {throw 'Publish failed'}
    Copy-Item -LiteralPath 'README.md','USAGE.md','THIRD-PARTY.md','LICENSE','LICENSE-AUDIT.md','licenses' -Recurse -Destination $out
    Copy-YumeCreamCorePayload -Payload $native -Destination $out
    $pack=@{Version=$version;PublishDir=$out;CoreDir=$CoreDir}
    if($OutputDir){$pack.OutputDir=$OutputDir}
    if($MakeNsis){$pack.MakeNsis=$MakeNsis}
    & ./packaging/pack.ps1 @pack
    Write-Output "Published to $out"
} finally {Pop-Location}
