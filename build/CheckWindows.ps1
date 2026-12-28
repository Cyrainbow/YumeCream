#requires -Version 7.0
[CmdletBinding()]
param([string]$Dotnet='dotnet.exe')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    & ./build/PrepareFonts.ps1
    $out = Join-Path $root ('.work/checks-' + [guid]::NewGuid().ToString('N'))
    $props = @('--artifacts-path',$out)
    & ./build/LicenseCheck.ps1
    & ./build/CheckModuleBoundaries.ps1 -Dotnet $Dotnet
    # Reuse the checker's generated WPF/restore outputs in the build below.
    # Debug and release have independent intermediate directories.
    & ./build/Architecture.ps1 -Dotnet $Dotnet -ArtifactsPath $out
    & $Dotnet restore src/AnimeDesk.csproj --locked-mode @props
    & $Dotnet build src/AnimeDesk.csproj -c Release --no-restore @props
    . ./build/MiSans.Resources.ps1
    Assert-YumeCreamFontResources -Directory "$out/bin/AnimeDesk/release_win-x64" -Embedded $false
    Assert-YumeCreamFontResources -Directory "$out/bin/AnimeDesk/release_win-x64" -Embedded $false -Mini
    # Each isolated build rejects dependencies on app types not part of its contract.
    & $Dotnet build tests/Playback/PlaybackChecks.csproj -c Release @props
    foreach ($name in 'LibraryChecks','PlaybackHostChecks','MetadataChecks','BackupChecks') {
        & $Dotnet build "tests/$name/$name.csproj" -c Release @props
        $exe = @(Get-ChildItem -LiteralPath "$out/bin/$name" -Recurse -Filter "$name.exe")
        if ($exe.Count -ne 1) { throw "Expected one test executable for $name." }
        if ($name -eq 'BackupChecks') {
            & $exe[0].FullName "$out/isolated"
            & $exe[0].FullName --exports "$out/exports"
        } else { & $exe[0].FullName }
    }
} finally { Pop-Location }
