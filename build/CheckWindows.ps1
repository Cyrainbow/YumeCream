#requires -Version 7.0
[CmdletBinding()]
param([string]$Dotnet='dotnet.exe')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    $out = Join-Path $root ('.work/checks-' + [guid]::NewGuid().ToString('N'))
    $props = @('-p:UseExternalCore=true','-p:UseMiSans=false','--artifacts-path',$out)
    & ./build/LicenseCheck.ps1
    & $Dotnet restore src/AnimeDesk.csproj --locked-mode @props
    & $Dotnet build src/AnimeDesk.csproj -c Release --no-restore @props
    . ./build/MiSans.Resources.ps1
    Assert-YumeCreamFontResources -Directory "$out/bin/AnimeDesk/release_win-x64" -Embedded $false
    foreach ($name in 'LibraryChecks','MetadataChecks','BackupChecks') {
        & $Dotnet build "tests/$name/$name.csproj" -c Release @props
        $exe = @(Get-ChildItem -LiteralPath "$out/bin/$name" -Recurse -Filter "$name.exe")
        if ($exe.Count -ne 1) { throw "Expected one test executable for $name." }
        if ($name -eq 'BackupChecks') {
            & $exe[0].FullName "$out/isolated"
            & $exe[0].FullName --exports "$out/exports"
        } else { & $exe[0].FullName }
    }
} finally { Pop-Location }
