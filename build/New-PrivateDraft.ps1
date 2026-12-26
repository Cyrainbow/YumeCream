#requires -Version 7.0
# Package a clean tagged checkout. Remote writes require the explicit -Upload switch.
[CmdletBinding()]
param(
    [string]$Repository,
    [string]$GitHubCli='gh',
    [string]$Dotnet,
    [string]$MakeNsis,
    [string]$CoreDir=(Join-Path $PSScriptRoot '../artifacts/local-core'),
    [Parameter(Mandatory)][string]$CoreSources,
    [Parameter(Mandatory)][string]$DatabaseSources,
    [switch]$Lean,
    [switch]$Upload
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$CoreDir=(Get-Item -LiteralPath $CoreDir).FullName
$CoreSources=(Get-Item -LiteralPath $CoreSources).FullName
$DatabaseSources=(Get-Item -LiteralPath $DatabaseSources).FullName
Push-Location -LiteralPath $root
try {
    $version=([xml](Get-Content -Raw -LiteralPath 'src/AnimeDesk.csproj')).Project.PropertyGroup[0].Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a numeric three-part version.' }
    $tag="v$version"
    $head=git rev-parse HEAD
    if ($LASTEXITCODE -or !$head) { throw 'Cannot determine HEAD.' }
    $target=git rev-parse --verify "refs/tags/$tag^{commit}"
    if ($LASTEXITCODE -or $head -cne $target) { throw "Check out $tag before preparing a draft." }
    function Assert-CleanTree {
        $changes=git status --porcelain=v1 --untracked-files=normal
        if ($LASTEXITCODE -or $changes) { throw 'Commit or set aside local changes before building.' }
    }
    function Assert-PrivateRepository {
        if ($Repository -notmatch '^[a-zA-Z0-9-]+/[a-zA-Z0-9._-]+$') { throw 'Provide owner/repository.' }
        $answer=& $GitHubCli api --hostname github.com "repos/$Repository"
        if ($LASTEXITCODE) { throw 'Cannot check repository visibility.' }
        $repo=$answer | ConvertFrom-Json
        if ($repo.id -ne 1512861019 -or $repo.owner.id -ne 372773905 -or $repo.private -ne $true -or $repo.visibility -cne 'private' -or $repo.full_name -ine $Repository -or $repo.fork) {
            throw 'Only a verified private, non-fork repository is supported.'
        }
        $tagObject=git rev-parse --verify "refs/tags/$tag"
        if ($LASTEXITCODE -or !$tagObject) { throw 'Cannot verify local tag.' }
        $remote=& $GitHubCli api --hostname github.com "repos/$Repository/git/ref/tags/$tag" --jq .object.sha
        if ($LASTEXITCODE -or $remote -cne $tagObject) { throw 'Local and remote tagged commits differ.' }
    }
    Assert-CleanTree
    python -B build/SourceGuard.py
    if ($LASTEXITCODE) { throw 'Source guard failed.' }
    if ($Upload) {
        if (!$Lean) {throw 'Bundled runtime and embedded font packages stay local.'}
        Assert-PrivateRepository
    }
    $out=Join-Path $root ('artifacts/draft-'+[guid]::NewGuid().ToString('N'))
    $params=@{OutputDir=$out;Lean=$Lean;Personal=(!$Lean)}
    if ($Dotnet) { $params.Dotnet=$Dotnet }
    if ($MakeNsis) { $params.MakeNsis=$MakeNsis }
    $params.CoreDir=$CoreDir
    & ./build/Release.ps1 @params
    & ./tests/NativeCore/VerifyPackages.ps1 -PackageDir $out -CoreDir $CoreDir -Lean:$Lean
    & ./build/PrepareAssets.ps1 -OutputDir $out -CoreDir $CoreDir -CoreSources $CoreSources -DatabaseSources $DatabaseSources -Lean:$Lean
    python -B build/SourceGuard.py --archive (Join-Path $out "YumeCream-$version-Source.zip")
    if ($LASTEXITCODE) { throw 'Source archive differs from release commit.' }
    $binaryPrefix=if($Lean){"YumeCream-$version-Lean"}else{"YumeCream-$version"}
    $packages=@("$binaryPrefix-Setup.exe","$binaryPrefix-Portable.zip",
                "YumeCream-$version-Source.zip","YumeCream-$version-CoreSources.zip","YumeCream-$version-DatabaseSources.zip")
    Assert-CleanTree
    if ($Upload) {
        Assert-PrivateRepository
        $assets=@(($packages+'SHA256SUMS.txt') | ForEach-Object {Join-Path $out $_})
        & $GitHubCli release create $tag --repo "github.com/$Repository" --draft --verify-tag --title "YumeCream $version" --notes '私人测试草稿。依赖许可与分发材料仍需复核，请勿对外分发。' @assets
        if ($LASTEXITCODE) { throw 'Upload interrupted. Inspect the private draft before retrying.' }
    }
    Write-Output "Local packages: $out"
} finally { Pop-Location }
