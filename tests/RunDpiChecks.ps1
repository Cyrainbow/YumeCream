#requires -Version 7.0
<#
.SYNOPSIS
    Render and audit the actual WPF library pages and playback controls off screen.
.EXAMPLE
    pwsh -File tests/RunDpiChecks.ps1 -Keep
.EXAMPLE
    pwsh -File tests/RunDpiChecks.ps1 -LocalMiSansArchive C:\Downloads\MiSans.zip
.NOTES
    Requires Windows x64, the three MiSans files in src/Fonts (or -SystemFonts), .NET 10 SDK and the
    restored .work/packages cache. Runs offline and never opens a visible window.
    -SystemFonts includes invalid archive checks and needs no Xiaomi files.
    -LocalMiSansArchive also tests opt-in import, rendering and reset inside a disposable build.
    These checks use the matching Xiaomi PDF next to the archive or in licenses.
    -Keep retains PNG files and logs under a private test directory.
#>
[CmdletBinding()]
param([string]$Root=(Split-Path -Parent $PSScriptRoot),[string]$Dotnet,[ValidateRange(80,150)][int]$UiZoom=100,[switch]$Keep,[string]$OutputRoot=[IO.Path]::GetTempPath(),[switch]$SystemFonts,[string]$LocalMiSansArchive)
$ErrorActionPreference='Stop'
if (!$IsWindows) { throw 'Windows WPF is required.' }
$Root=(Resolve-Path -LiteralPath $Root).Path
if($LocalMiSansArchive){
    $SystemFonts=$true
    $LocalMiSansArchive=(Resolve-Path -LiteralPath $LocalMiSansArchive).Path
    $side=Split-Path -Parent $LocalMiSansArchive
    $license=@((Join-Path $side 'MiSans字体知识产权许可协议.pdf'),(Join-Path $side 'MiSans-Agreement.pdf'),
        (Join-Path $Root 'licenses/MiSans-Agreement.pdf')) | Where-Object {Test-Path -LiteralPath $_ -PathType Leaf} | Select-Object -First 1
    if(!$license){throw 'Please provide the original Xiaomi license PDF next to the archive.'}
}
if (!$Dotnet) {
    $Dotnet=Join-Path $Root '.tools/dotnet/dotnet.exe'
    if (!(Test-Path -LiteralPath $Dotnet)) { $Dotnet=(Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source }
}
$Dotnet=(Resolve-Path -LiteralPath $Dotnet).Path
$packages=Join-Path $Root '.work/packages'
if (!(Test-Path -LiteralPath $packages -PathType Container)) { throw 'Restore packages into .work/packages first.' }
$leaf='AnimeDesk-Dpi-'+[guid]::NewGuid().ToString('N')
$run=[IO.Path]::GetFullPath((Join-Path $OutputRoot $leaf))
New-Item -ItemType Directory -Path $run | Out-Null
foreach ($dir in 'src','tests','temp') { New-Item -ItemType Directory -Path (Join-Path $run $dir) | Out-Null }
$log=$null
function Invoke-DpiProcess([string]$File,[string[]]$Arguments) {
    $info=[Diagnostics.ProcessStartInfo]::new($File)
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true
    $info.RedirectStandardError=$true
    $info.WorkingDirectory=$run
    foreach($arg in $Arguments) { $info.ArgumentList.Add($arg) }
    $info.Environment['DOTNET_ROOT']=Split-Path -Parent $Dotnet
    $info.Environment['DOTNET_CLI_HOME']=Join-Path $run 'home'
    $info.Environment['DOTNET_CLI_TELEMETRY_OPTOUT']='1'
    $info.Environment['DOTNET_GENERATE_ASPNET_CERTIFICATE']='false'
    $info.Environment['DOTNET_NOLOGO']='1'
    $info.Environment['NUGET_PACKAGES']=$packages
    if($profileDir){$info.Environment['ANIME_TEST_ROOT']=$profileDir}
    $info.Environment['TEMP']=$info.Environment['TMP']=Join-Path $run 'temp'
    $p=[Diagnostics.Process]::Start($info)
    try {
        $stdout=$p.StandardOutput.ReadToEndAsync()
        $stderr=$p.StandardError.ReadToEndAsync()
        if (!$p.WaitForExit(180000)) { $p.Kill($true); $p.WaitForExit(); throw "Timed out running $File." }
        if ($p.ExitCode -ne 0) { Write-Host $stdout.Result;Write-Host $stderr.Result;throw "$File returned exit code $($p.ExitCode)." }
    } finally { $p.Dispose() }
}
try {
    Get-ChildItem -LiteralPath (Join-Path $Root 'src') | Where-Object Name -NotIn @('bin','obj','Data','native','Fonts') |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $run 'src') -Recurse }
    $fontDir=New-Item -ItemType Directory -Path (Join-Path $run 'src/Fonts')
    Copy-Item -LiteralPath (Join-Path $Root 'src/Fonts/UiFonts.props') -Destination $fontDir.FullName
    Copy-Item -LiteralPath (Join-Path $Root 'src/Fonts/LocalMiSans.cs') -Destination $fontDir.FullName
    if(!$SystemFonts){
        foreach($name in 'Regular','Demibold','Semibold'){
            Copy-Item -LiteralPath (Join-Path $Root "src/Fonts/MiSans-$name.ttf") -Destination $fontDir.FullName
        }
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'DpiVerify.cs') -Destination (Join-Path $run 'tests/ShellVerify.cs')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'GlyphAudit.cs') -Destination (Join-Path $run 'src/GlyphAudit.cs')
    Invoke-DpiProcess $Dotnet @('build','src/AnimeDesk.csproj','--disable-build-servers','-c','Release','-o','bin',
        "-p:UseMiSans=$(!$SystemFonts)",'-p:StartupObject=AnimeDesk.DpiEntry','-p:Verification=true','-p:RestoreLockedMode=true','-p:NuGetAudit=false','--source',$packages)
    if($SystemFonts){
        $profileDir=(New-Item -ItemType Directory -Path (Join-Path $run 'font-checks')).FullName
        $log=Join-Path $profileDir 'dpi.log'
        $options=@('--verify','--font-checks')
        if($LocalMiSansArchive){$options+=@($LocalMiSansArchive,$license)}
        Invoke-DpiProcess (Join-Path $run 'bin/YumeCream.exe') $options
        Write-Host (Get-Content -LiteralPath $log -Tail 1)
    }
    # Dynamically created WPF templates can reuse the first DPI in the process.
    # Isolate each DPI, then verify the recorded counts against the first run.
    $baseline=$null
    foreach($percent in '100','125','150'){
        $profileDir=(New-Item -ItemType Directory -Path (Join-Path $run $percent)).FullName
        $log=Join-Path $profileDir 'dpi.log'
        $options=@('--verify',$percent,"$UiZoom")
        if($LocalMiSansArchive){
            $options+='--expect-local'
            if($percent -eq '150'){$options+='--restore-fonts'}
        }
        if($Keep){$options+='--images'}
        Invoke-DpiProcess (Join-Path $run 'bin/YumeCream.exe') $options
        $lines=[IO.File]::ReadAllLines($log)
        $shapes=@($lines -match '^OK ' -replace '-(100|125|150)-','-' -replace ' \d+x\d+ ',' ' -replace ' dpi=.*$','')
        if($shapes.Count -ne 100 -or $lines[-1] -ne 'PASS 100 DPI views'){throw "Incomplete $percent% run."}
        if($baseline){
            $diff=Compare-Object -ReferenceObject $baseline -DifferenceObject $shapes
            if($diff){throw "Label or button count changed at $percent%: $($diff | Out-String)"}
        } else { $baseline=$shapes }
        Write-Host "$percent%  $($lines[-1])"
    }
    if($LocalMiSansArchive){
        $profileDir=(New-Item -ItemType Directory -Path (Join-Path $run 'font-reset')).FullName
        $log=Join-Path $profileDir 'dpi.log'
        Invoke-DpiProcess (Join-Path $run 'bin/YumeCream.exe') @('--verify','--check-reset')
        Write-Host (Get-Content -LiteralPath $log -Tail 1)
    }
    Write-Host 'PASS 300 frames (25 views x 2 sizes x 2 themes x 3 DPI settings).'
} catch {
    $Keep=$true
    if($log -and (Test-Path -LiteralPath $log)){Write-Host ([IO.File]::ReadAllText($log))}
    throw
} finally {
    if ($Keep) { Write-Host "Test data retained at $run" }
    else {
        $actual=Get-Item -LiteralPath $run
        if ($actual.FullName -ne $run -or $actual.LinkType -or $actual.Name -notmatch '^AnimeDesk-Dpi-[0-9a-f]{32}$'){
            throw 'Unexpected test path. Cleanup skipped.'
        }
        Remove-Item -LiteralPath $actual.FullName -Recurse -Force
    }
}
