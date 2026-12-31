#requires -Version 7.0
# Project source and approved documentation only. No toolchains, binary dependencies or profiles.
[CmdletBinding()]
param([string] $OutputDir = (Join-Path $PSScriptRoot '../dist'))
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$version=([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'src/AnimeDesk.csproj'))).Project.PropertyGroup[0].Version
$entries=@('.github/workflows/windows.yml','build/hooks/pre-push','build/SourceGuard.py','LICENSE','LICENSE-AUDIT.md','licenses/MiSans-Agreement.pdf','.gitattributes','README_EN.md','USAGE.md','CHANGELOG.md','CONTRIBUTING.md','docs/empty-library.png','README.md','DEVELOPMENT.md','THIRD-PARTY.md','.gitignore','packaging/README.md','tests/BackupChecks/README.md')
$entries+='build/WindowsScope.py'
$entries+=@('AGENTS.md','.github/pull_request_template.md',
            '.github/ISSUE_TEMPLATE/bug_report.md','.github/ISSUE_TEMPLATE/feature_request.md')
$entries+=@('ARCHITECTURE.md','DESIGN-SYSTEM.md','TESTING.md','docs/adr/README.md',
            'docs/adr/0001-modular-monolith.md','docs/adr/0002-playback-core.md',
            'docs/adr/0003-fonts.md','docs/adr/0004-silent-mini.md',
            'docs/adr/0005-text-rendering.md','docs/adr/0006-capture-editing.md',
            'docs/adr/0007-ownership-and-checks.md','docs/adr/0008-mini-typography.md',
            'docs/adr/0009-local-commits-and-boundaries.md','docs/adr/0010-media-identity.md',
            'docs/adr/0011-shell-modules.md','docs/adr/0012-module-permissions.md',
            'docs/adr/0013-player-capture.md','docs/adr/0014-metadata-sessions.md',
            'docs/adr/0015-playback-clock.md','docs/adr/0016-gallery.md')
$entries+=@('build/Architecture/Architecture.csproj','build/Architecture/Program.cs',
            'build/Architecture/Graph.cs','build/Architecture/Analysis.cs','build/Architecture/Checks.cs',
            'build/Architecture/Ownership.cs','build/Architecture/Examples.cs')
$entries+=@('docs/screenshots/README.md','docs/RELEASE.md',
            'docs/screenshots/home-light.png',
            'docs/screenshots/home-dark.png',
            'docs/screenshots/library.png',
            'docs/screenshots/episodes.png',
            'docs/screenshots/review.png',
            'docs/screenshots/playback.png')
$allow=@{
    'src'=@('.cs','.csproj','.xaml','.manifest','.md','.ico','.png','.json','.props')
    'mini'=@('.cs','.csproj','.xaml')
    'tests'=@('.cs','.csproj','.ps1','.py')
    'packaging'=@('.ps1','.nsi')
    'build'=@('.ps1','.py','.sh','.json','.txt','.md')
    'licenses'=@('.txt')
}
foreach($dir in $allow.Keys) {
    $all=Get-ChildItem -LiteralPath (Join-Path $root $dir) -Recurse -Force
    foreach($f in $all) {
        $relative=[IO.Path]::GetRelativePath($root,$f.FullName).Replace('\','/')
        if($relative -match '/(?:bin|obj|Data|backups|cache|images|shots|\.vs|\.git|\.work|\.tools|packages|node_modules)(?:/|$)' -or
           ($relative -match '/native/' -and $relative -notmatch '^build/native/')) {continue}
        if($f.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {throw "Unexpected link: $relative"}
        if($f.PSIsContainer){continue}
        if($f.Extension -notin $allow[$dir]){continue}
        if($f.Extension -eq '.props' -and $relative -ne 'src/Fonts/UiFonts.props'){continue}
        if($f.Extension -eq '.json' -and $relative -notin 'src/packages.lock.json','build/native/lock.json','build/native/payload.json'){continue}
        if($dir -eq 'build' -and $f.Extension -ne '.ps1' -and $relative -notmatch '^build/(?:database/(?:Sources\.py|README\.md)|native/(?:DISTRIBUTION\.md|core\.py|Sources\.py|ci-requirements\.txt|ffmpeg\.sh|lock\.json|payload\.json|README\.md|notices/(libass-0\.17\.5-COPYING|libdovi-RUST-NOTICES|libplacebo-shaderc-NOTICES)\.txt))$'){continue}
        if($f.Extension -in '.png','.ico' -and $dir -eq 'src' -and $relative -notmatch '^src/Art/'){continue}
        $entries+=$relative
    }
}
$entries=$entries | Sort-Object -Unique
$profilePattern='(?i)(?:[A-Z]:[\\/]+(?:Users|Documents and Settings)[\\/]+|/(?:Users|home)/)'
foreach($name in $entries) {
    $path=Join-Path $root $name
    $entry=Get-Item -LiteralPath $path
    if($entry.PSIsContainer -or $entry.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){throw "Expected source file: $name"}
    if($entry.Extension -notin '.ico','.png','.pdf' -and
       ((Get-Content -Raw -LiteralPath $path) -match $profilePattern -or
        ($env:USERPROFILE -and (Select-String -LiteralPath $path -SimpleMatch $env:USERPROFILE -Quiet)))) {
        throw "Profile path in $name"
    }
}
$dist=[IO.Path]::GetFullPath($OutputDir,$PWD.Path)
$null=[IO.Directory]::CreateDirectory($dist)
$file=Join-Path $dist "YumeCream-$version-Source.zip"
$temp=$file+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
$zip=[IO.Compression.ZipFile]::Open($temp,[IO.Compression.ZipArchiveMode]::Create)
try{
    foreach ($name in $entries){
        $null=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $root $name),"YumeCream/$name",[IO.Compression.CompressionLevel]::Fastest)
    }
} finally {$zip.Dispose()}
[IO.File]::Move($temp,$file,$true)
Get-FileHash -LiteralPath $file -Algorithm SHA256
