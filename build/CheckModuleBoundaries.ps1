#requires -Version 7.0
# Check evaluated build inputs, including implicit SDK globs and linked source.
[CmdletBinding()]
param([string]$Dotnet='dotnet.exe')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
function Get-ModuleInputs([string]$Name) {
    $json=& $Dotnet msbuild (Join-Path $root $Name) -nologo -p:Configuration=Release -getItem:Compile,ProjectReference,Page,UiFace,Content,Resource,EmbeddedResource
    if ($LASTEXITCODE) {throw "Cannot evaluate $Name"}
    ($json | ConvertFrom-Json).Items
}
function Get-ModulePaths($Items) {
    foreach ($inputFile in $Items) {
        [IO.Path]::GetRelativePath($root,$inputFile.FullPath).Replace('\','/')
    }
}

$app=Get-ModuleInputs 'src/AnimeDesk.csproj'
$mini=Get-ModuleInputs 'mini/YumeCream.Mini.csproj'
# Packaging also has a strict file list. Check earlier, before test code
# can be compiled or embedded into a legitimate application binary.
foreach ($product in @($app,$mini)) {
    foreach ($group in 'Compile','Page','Content','Resource','EmbeddedResource','ProjectReference') {
        foreach ($path in Get-ModulePaths $product.$group) {
            if ($path -like 'tests/*') {throw "Test input in shipping application ($group): $path"}
        }
    }
}
Write-Host 'PASS release applications exclude test sources, assets and projects.'
$hostTests=Get-ModuleInputs 'tests/PlaybackHostChecks/PlaybackHostChecks.csproj'
$playerTests=Get-ModuleInputs 'tests/Playback/PlaybackChecks.csproj'
$metadataTests=Get-ModuleInputs 'tests/MetadataChecks/MetadataChecks.csproj'
$metadataFiles=@(Get-ModulePaths $metadataTests.Compile)
$shared=@('src/LocalPlayerCore.cs','src/MiniContracts.cs','src/Playback/SubtitleLanguage.cs','src/SoftBorder.cs',
    'src/SharpText.cs','src/TextRaster.cs','src/Fonts/UiTypeface.cs','src/Fonts/VerifiedMiSans.cs')
# The companion uses the same pins and only the regular face. It may not link
# the font installer, downloader, profile, main window or application assembly.
$overlayFonts=@(Get-ModulePaths $mini.UiFace)
if ($overlayFonts.Count -ne 1 -or $overlayFonts[0] -cne 'src/Fonts/SourceHanSansCN-Regular.otf') {
    throw 'Unexpected mini overlay font input.'
}
foreach ($path in Get-ModulePaths ($mini.Compile + $mini.Page)) {
    if (!$path.StartsWith('mini/') -and $path -notin $shared) {throw "Unexpected source dependency of mini player: $path"}
}
if ($mini.ProjectReference.Count) { throw 'The mini process must build without a reference to the main application.' }
foreach ($reference in $app.ProjectReference) {
    if ((Get-ModulePaths $reference) -eq 'mini/YumeCream.Mini.csproj' -and $reference.ReferenceOutputAssembly -ne 'false') {
        throw 'The main application must not load the mini player assembly.'
    }
}
$hostFiles=@(Get-ModulePaths $hostTests.Compile)
$playerFiles=@(Get-ModulePaths ($playerTests.Compile + $playerTests.Page))
foreach ($path in Get-ModulePaths ($app.Compile + $app.Page)) {
    if ($path.StartsWith('mini/')) { throw "Mini player internals compiled into main app: $path" }
    if ($path.StartsWith('src/Metadata/') -and $path -notin $metadataFiles) { throw "Missing independent metadata test input: $path" }
    if ($path.StartsWith('src/PlaybackHost/') -and $path -notin $hostFiles) { throw "Missing coordination test input: $path" }
    if (($path.StartsWith('src/Playback/Capture/') -or $path.StartsWith('src/Playback/PlayerState/')) -and $path -notin $hostFiles) {
        throw "Missing independent playback rule test input: $path"
    }
    if ($path.StartsWith('src/Playback/') -and $path -notin $playerFiles) { throw "Missing standalone playback test input: $path" }
}
if ($hostTests.ProjectReference.Count -or $playerTests.ProjectReference.Count -or $metadataTests.ProjectReference.Count) {
    throw 'Keep the metadata, playback and coordination checks independent of application projects.'
}
Write-Host 'PASS mini process dependency boundary and standalone metadata/playback/coordination build coverage.'
