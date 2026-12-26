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
    $notes=(Get-Content -Raw -LiteralPath 'docs/RELEASE.md').Trim()
    if (!$notes.StartsWith("# YumeCream $version ")) {throw 'Review release notes for this version'}
    @"
$notes

## 源码核验

本次草稿对应提交 [$($head.Substring(0,12))](https://github.com/Cyrainbow/YumeCream/commit/$head)。校验值适用于本次工作流生成的源码包，不适用于 GitHub 自动生成的压缩文件。

- 按 DEVELOPMENT.md 在 Windows x64 上构建，使用 LICENSE 和 THIRD-PARTY.md 核对许可。
- 源码压缩包为 $name。解压前请核对 SHA-256。
- 源码包不包含播放器动态库、字体原文件、运行时、视频或个人片库。
- 对外分发前请核对 LICENSE-AUDIT.md。此说明没有批准二进制分发。

    $hash
"@ | Set-Content -Encoding utf8 -LiteralPath "$Directory/DRAFT.md"
} finally { Pop-Location }
