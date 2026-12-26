#requires -Version 7.0
# Draft a Markdown note for review, never create a remote release.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$Directory=(Get-Item -LiteralPath $Directory).FullName
$version=([xml](Get-Content -Raw -LiteralPath "$root/src/AnimeDesk.csproj")).Project.PropertyGroup[0].Version
$name="YumeCream-$version-Source.zip"
$path=Join-Path $Directory $name
Push-Location $root
try {
    $head=git rev-parse --verify HEAD
    if ($LASTEXITCODE -or $head -notmatch '^[a-f0-9]{40}$') {throw 'Unknown source revision'}
    python -B build/SourceGuard.py --archive $path
    if ($LASTEXITCODE) { throw 'Cannot prepare a draft from unverified sources.' }
    $hash=(Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
    "$hash  $name" | Set-Content -Encoding utf8 -LiteralPath "$Directory/SHA256SUMS.txt"
    $changes=Get-Content -Raw -LiteralPath CHANGELOG.md
    $section=[regex]::Match($changes,'(?ms)^## [^\r\n]+\r?\n(?<notes>.*?)(?=^## |\z)')
    if (!$section.Success) {throw 'Missing changelog entry'}
    @"
# YumeCream · 源码发布说明草稿

项目版本号为 $version，提交为 [$($head.Substring(0,12))](https://github.com/Cyrainbow/YumeCream/commit/$head)。
此草稿仅供维护者复核。对应源码以提交编号为准，未创建版本标签或发布软件。

## 变更

$($section.Groups['notes'].Value.Trim())

## 构建与核对

- 按 DEVELOPMENT.md 在 Windows x64 上构建，使用 LICENSE 和 THIRD-PARTY.md 核对许可。
- 源码压缩包为 $name。解压前请核对 SHA-256。
- 源码包不包含播放器动态库、字体原文件、运行时、视频或个人片库。
- 对外分发前请核对 LICENSE-AUDIT.md。此说明没有批准二进制分发。

    $hash
"@ | Set-Content -Encoding utf8 -LiteralPath "$Directory/DRAFT.md"
} finally { Pop-Location }
