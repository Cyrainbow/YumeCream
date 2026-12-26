#requires -Version 7.0
[CmdletBinding()]
param([string] $Dotnet, [string] $MakeNsis,
      [string] $CoreDir = (Join-Path $PSScriptRoot '../artifacts/local-core'), [string] $OutputDir,
      [switch] $Lean, [switch] $Personal, [switch] $Public)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if (!$Dotnet) {
    $Dotnet=Join-Path $root '.tools/dotnet/dotnet.exe'
    if (!(Test-Path -LiteralPath $Dotnet)) { $Dotnet=(Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source }
}
$Dotnet=(Resolve-Path -LiteralPath $Dotnet).Path
if (($Personal -and ($Public -or $Lean)) -or ($Public -and $Lean)) { throw 'Choose just one edition.' }
if (!$Personal -and !$Lean) { $Public = $true }
if ($Public) {
    if ($PSBoundParameters.ContainsKey('CoreDir')) { throw 'Public packages never take a CoreDir. For your own offline copy, specify -Personal.' }
    $Lean = $true
} else {
    $CoreDir=(Resolve-Path -LiteralPath $CoreDir).Path
    . (Join-Path $root 'build/native/Payload.ps1')
    $native=Get-YumeCreamCorePayload -CoreDir $CoreDir
}
if ($OutputDir) { $OutputDir=[IO.Path]::GetFullPath($OutputDir,$PWD.Path) }
Push-Location -LiteralPath $root
try {
    if (!$Lean) { & ./build/get-misans.ps1 }
    $version=([xml](Get-Content -Raw -LiteralPath 'src/AnimeDesk.csproj')).Project.PropertyGroup[0].Version
    $out=Join-Path $root ('artifacts/publish-'+[guid]::NewGuid().ToString('N'))
    # Incremental WPF builds can retain a generated XAML helper from a prior
    # configuration. Keep intermediate files private to this release.
    $build=Join-Path $root ('.work/release-'+[guid]::NewGuid().ToString('N'))
    $bundled=(!$Lean).ToString().ToLowerInvariant()
    $props=@("-p:PublicEdition=$($Public.ToString().ToLowerInvariant())",'-p:UseExternalCore=true',"-p:UseMiSans=$bundled","-p:SelfContained=$bundled",'-p:Verification=false','--artifacts-path',$build,'-r','win-x64')
    & $Dotnet restore src/AnimeDesk.csproj --locked-mode --packages .work/packages @props
    if ($LASTEXITCODE) {throw 'Package restore failed'}
    & $Dotnet publish src/AnimeDesk.csproj -c Release --no-restore @props -o $out
    if ($LASTEXITCODE) {throw 'Publish failed'}
    Copy-Item -LiteralPath 'README.md','USAGE.md','THIRD-PARTY.md','LICENSE','LICENSE-AUDIT.md' -Destination $out
    if ($Lean) {
        [void][IO.Directory]::CreateDirectory("$out/licenses")
        Copy-Item -Path 'licenses/*.txt' -Destination "$out/licenses"
    } else {
        Copy-Item -LiteralPath 'licenses' -Recurse -Destination $out
    }
    if (!$Public) { Copy-YumeCreamCorePayload -Payload $native -Destination $out }
    $pack=@{Version=$version;PublishDir=$out;CoreDir=$CoreDir;Lean=$Lean;Public=$Public}
    if($OutputDir){$pack.OutputDir=$OutputDir}
    if($MakeNsis){$pack.MakeNsis=$MakeNsis}
    & ./packaging/pack.ps1 @pack
    Write-Output "Published to $out"
} finally {Pop-Location}
