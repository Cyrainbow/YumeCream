#requires -Version 7.0
# Run from a prepared checkout. Uses the installed SDK's compiler and the real
# WPF builds. The tool and its Roslyn files never enter app build outputs.
[CmdletBinding()]
param([string]$Dotnet='dotnet.exe',[string]$ArtifactsPath)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$ArtifactsPath){$ArtifactsPath=Join-Path $root ('.work/architecture-'+[guid]::NewGuid().ToString('N'))}
$out=[IO.Path]::GetFullPath($ArtifactsPath,$PWD.Path)
$dotnetPath=(Get-Command $Dotnet -CommandType Application | Select-Object -First 1).Source
& $dotnetPath build "$PSScriptRoot/Architecture/Architecture.csproj" -c Release --artifacts-path "$out/inspector" -v:q
if($LASTEXITCODE){throw 'Architecture checker build failed'}
$tool="$out/inspector/bin/Architecture/release/Architecture.dll"
# The malformed examples must exit specifically with a policy violation.
# A tool crash, missing compiler or accidental success must not count as a rejection.
function Test-CheckerExample([string]$Name,[int]$Code,[string[]]$Expect) {
    $PSNativeCommandUseErrorActionPreference=$false
    $message=& $dotnetPath $tool --example $Name
    $missing=@($Expect | Where-Object { ($message -join " ") -notmatch $_ })
    if($LASTEXITCODE -ne $Code -or $missing.Count) {
        throw "Unexpected architecture result for $Name, status $LASTEXITCODE. $message"
    }
    Write-Host "PASS architecture example $Name (exit $Code)."
}
Test-CheckerExample clean 0 'PASS'
Test-CheckerExample policy 0 'PASS'
Test-CheckerExample policy-cycle 1 @(
    'module policy cycle \[contract, feature, screen\]', 'Unused module permission contract -> screen'
)
Test-CheckerExample policy-invalid 1 @(
    'Unknown module target screen -> unknown', 'Duplicate module permission screen -> feature',
    'Unused module permission screen -> contract', 'No production source for module obsolete',
    'Missing module policy for isolated', 'module policy cycle \[obsolete\]'
)
Test-CheckerExample ambient-access 1 @(
    'Forbidden views -> model.*Ui.cs:1', 'Forbidden presentation -> metadata.*NavigationState.cs:1'
)
Test-CheckerExample ownership 0 'PASS'
Test-CheckerExample gallery 0 'PASS'
Test-CheckerExample gallery-direction 1 @(
    'Forbidden gallery -> player .*Query.cs:1', 'Forbidden gallery -> gallery file access.*Query.cs:1',
    'Forbidden raw library query LibraryState.Gallery.*GalleryHost.cs:4',
    'Forbidden model write GallerySettings.Blur.*GalleryHost.cs:4',
    'Forbidden model write GallerySettings.Albums.*GalleryHost.cs:5',
    'Forbidden model write Capture.Id.*GalleryHost.cs:6',
    'Forbidden write entry GalleryArchive.SetDisplay.*GalleryHost.cs:7',
    'Forbidden write entry GalleryArchive.Remove.*GalleryHost.cs:8',
    'Forbidden gallery file implementation GalleryRecycle.*GalleryHost.cs:9',
    'Forbidden application -> direct gallery file write.*GalleryHost.cs:10',
    'Forbidden write entry GalleryArchive.EnsureCaptureIds.*GalleryHost.cs:11',
    'Forbidden model write GallerySettings.DeleteReceipt.*GalleryHost.cs:12',
    'Forbidden model write GallerySettings.RetainedCopies.*GalleryHost.cs:13',
    'Forbidden gallery file implementation GalleryRecovery.*GalleryHost.cs:14',
    'Forbidden model write Capture.AlbumIds.*Page.cs:4',
    'Forbidden raw library query LibraryState.Captures.*Page.cs:5',
    'Forbidden write entry GalleryArchive.AddImports.*Page.cs:6',
    'Forbidden write entry GalleryArchive.Relocate.*Page.cs:6',
    'Forbidden gallery file implementation GalleryCopies.*Page.cs:7',
    'Forbidden gallery-ui -> direct gallery file write.*Page.cs:8',
    'Forbidden gallery-files -> native import.*Other.cs:5'
)
Test-CheckerExample gallery-native 1 @(
    'Forbidden gallery-files -> unsafe native search path.*GalleryRecycle.cs:4',
    'Forbidden gallery-files -> native import.*GalleryRecycle.cs:5'
)
Test-CheckerExample safe-collections 0 'PASS'
Test-CheckerExample conditional-writes 1 @(
    'model write LibraryState.History.*Panel.cs:5', 'model write Settings.Filters.*Panel.cs:6',
    'model write LibraryState.Seasons.*Panel.cs:7', 'model write LibraryState.Captures.*Panel.cs:8',
    'model write LibraryState.Captures.*AnimeDesk.Intersection', 'model write LibraryState.Captures.*AnimeDesk.Difference'
)
Test-CheckerExample new-query 1 'Unclassified module.*OtherQuery.cs:1'
Test-CheckerExample collections 1 @(
    'model write LibraryState.Seasons.*Media.cs:', 'model write LibraryState.Seasons.*Panel.cs:',
    'model write LibraryState.Seasons.*GalleryArchive.cs:', 'model write Season.Episodes','model write Episode.Files','model write Settings.Filters'
)
Test-CheckerExample aliases 1 @(
    'model write LibraryState.History.*HistoryQuery.cs:', 'model write LibraryState.History.*Panel.cs:',
    'model write LibraryState.Seasons','model write Season.Episodes',
    'model write Episode.Files','model write Settings.Filters'
)
Test-CheckerExample transaction 1 'model write Episode.Files.*Foreign.cs:1'
Test-CheckerExample write-owners 1 @(
    'write entry Store.Backup','write entry Store.Save ','write entry Store.SavePlayback',
    'write entry GalleryArchive.Register','write entry SeasonEdits.Rate'
)
Test-CheckerExample writes 1 @(
    'model write MediaFile.Position','model write Capture.Favorite','model write WatchSession.Seconds',
    'model write LibraryState.History','model write LibraryState.Captures','model write Season.Name',
    'write entry Watch.Update'
)
Test-CheckerExample shell-query 1 @(
    'raw library query LibraryState.History.*Collection.cs:1',
    'raw library query LibraryState.Captures.*Collection.cs:1'
)
Test-CheckerExample shell-part 1 'Cross-module partial AnimeDesk.Shell.*TrayIcon.cs:1'
Test-CheckerExample partial-role 1 'Cross-module partial AnimeDesk.Store.*Another.cs:1'
Test-CheckerExample indirect 1 'module cycle \[gallery, gallery-ui, query\]'
Test-CheckerExample settings-direction 1 'Forbidden settings-ui -> application.*Panel.cs:1'
Test-CheckerExample export-direction 1 @(
    'Forbidden capture-export -> model.*CaptureExport.cs:1',
    'Forbidden application -> capture-export.*Shell.cs:1',
    'Forbidden player -> capture-export.*PlayerWindow.cs:1'
)
Test-CheckerExample metadata 0 'PASS'
Test-CheckerExample metadata-direction 1 @(
    'Forbidden metadata-match -> metadata-ui .*Search.cs:1', 'Forbidden metadata-match -> metadata-discovery .*Search.cs:1',
    'Forbidden metadata -> metadata-match .*Other.cs:1', 'Unclassified module.*Metadata/Future/Rule.cs:1',
    'Forbidden model write Season.BangumiId .*Search.cs:1', 'Forbidden model write Season.Name .*Board.cs:1',
    'Forbidden write entry MetadataWriter.Merge .*Match.cs:1', 'Forbidden write entry MetadataJobs.Cancel .*Board.cs:1',
    'Forbidden write entry MetadataJobs.Cancel .*Match.cs:1'
)
Test-CheckerExample clock 0 'PASS'
Test-CheckerExample clock-direction 1 @(
    'Forbidden playback-clock -> player-state .*PlaybackClock.cs:1',
    'Forbidden playback-clock -> host .*PlaybackClock.cs:1',
    'Forbidden host -> player-state .*MiniTimeline.cs:1'
)
Test-CheckerExample capture 0 'PASS'
Test-CheckerExample player-part 1 @(
    'Cross-module partial AnimeDesk.PlayerWindow.*PlayerCaptureUi.cs:1', 'Unclassified module.*Future/Other.cs:1'
)
Test-CheckerExample capture-direction 1 @(
    'Forbidden capture -> player .*Session.cs:2', 'Forbidden capture -> capture-ui .*Session.cs:2',
    'Forbidden decoder access.*Session.cs:2', 'Forbidden capture -> media .*Session.cs:2',
    'Forbidden capture -> storage .*Session.cs:3', 'Forbidden write entry Store.Save .*Session.cs:3',
    'Forbidden capture -> model .*Session.cs:4', 'Forbidden model write MediaFile.Position .*Session.cs:4',
    'Forbidden capture -> gallery .*Session.cs:5', 'Forbidden write entry GalleryArchive.Register .*Session.cs:5',
    'Forbidden capture-ui -> player .*PlayerCaptureUi.cs:1',
    'Forbidden player-overlay -> capture-ui .*PlaybackOverlay.xaml.cs:1',
    'Forbidden frame-image -> player .*FrameImage.cs:1', 'Forbidden player-state -> player .*Seek.cs:1'
)
Test-CheckerExample allowed-projects 0 'PASS'
Test-CheckerExample project-direction 1 @(
    'src/AnimeDesk.csproj -> mini/YumeCream.Mini.csproj \(compile\)',
    'mini/YumeCream.Mini.csproj -> src/AnimeDesk.csproj \(build-only\)',
    'tests/Playback/PlaybackChecks.csproj -> src/AnimeDesk.csproj \(compile\)'
)
Test-CheckerExample partial 1 'type cycle.*Partial.cs:'
foreach($fixture in 'generic','alias','nested','pointer'){
    Test-CheckerExample $fixture 1 'type cycle \[Branch, Leaf\].*Branch.cs:'
}
Test-CheckerExample modules 1 'module cycle.*Dependency.cs:'
Test-CheckerExample direction 1 'Forbidden.*Dependency.cs:'
Test-CheckerExample projects 1 'project cycle.*build-only'
Test-CheckerExample unknown 1 'Unclassified module.*Future/Rule.cs:'
Test-CheckerExample engine 1 'Forbidden decoder access.*PlaybackLaunch.cs:'
Test-CheckerExample engine-alias 1 'Forbidden decoder access.*PlaybackLaunch.cs:2'
Test-CheckerExample interop 1 'Forbidden host -> native import.*Late.cs:'
Test-CheckerExample safe-native-search 0 'PASS'
Test-CheckerExample safe-mini-job 0 'PASS'
Test-CheckerExample forbidden-mini-kernel32 1 @(
    'Forbidden application -> native import.*MiniSession.cs:5',
    'Forbidden application -> unsafe native search path.*MiniSession.cs:6'
)
Test-CheckerExample native-search-path 1 'Forbidden mini -> unsafe native search path.*MiniWindow.Native.cs:3'
Test-CheckerExample direct-http 1 @(
    'direct HTTP.*Rule.cs:2', 'direct HTTP.*Rule.cs:3', 'direct HTTP.*Rule.cs:4', 'direct HTTP.*Rule.cs:5'
)
& $dotnetPath $tool $root $dotnetPath $out
if($LASTEXITCODE){throw 'Project, module or C# architecture check failed.'}
