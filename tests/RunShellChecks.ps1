#requires -Version 7.0
<#
.SYNOPSIS
    Run a silent, four-launch Windows desktop test with synthetic clips and a temporary database.
.EXAMPLE
    pwsh -File tests/RunShellChecks.ps1 -Keep
.EXAMPLE
    pwsh -File tests/RunShellChecks.ps1 -DialogsOnly -Keep
.EXAMPLE
    pwsh -File tests/RunShellChecks.ps1 -GalleryHd
.NOTES
    Requires Windows x64, an interactive desktop, local FFmpeg with libx264, .NET 10 SDK
    (.tools/dotnet or PATH), artifacts/local-core and the restored .work/packages cache.
    Prepare the native libraries with python -B build/native/core.py --output artifacts/local-core and populate the cache
    with dotnet restore src/AnimeDesk.csproj --locked-mode --packages .work/packages.
    The runner itself builds offline. Pass -Keep to retain verify.log, PNGs and test data.
#>
[CmdletBinding()]
param(
    [switch]$Keep,
    [switch]$DialogsOnly,
    [ValidateRange(80,150)][int]$DialogZoom=100,
    [switch]$PerformanceOnly,
    [switch]$GalleryOnly,
    [switch]$GalleryStress,
    [switch]$GalleryHd,
    [string]$FFmpeg,
    [string]$Dotnet,
    [string]$CoreDir=(Join-Path $PSScriptRoot '../artifacts/local-core'),
    [ValidateRange(20,900)][int]$TimeoutSeconds=120
)
$ErrorActionPreference='Stop'
if (!$IsWindows) { throw 'This test requires an interactive Windows desktop.' }
$root=Split-Path -Parent $PSScriptRoot
$packages=Join-Path $root '.work/packages'
if (!$Dotnet) {
    $Dotnet=Join-Path $root '.tools/dotnet/dotnet.exe'
    if (!(Test-Path -LiteralPath $Dotnet)) { $Dotnet=(Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source }
}
if ($GalleryHd -and $GalleryStress) { throw 'Run the HD and small-image suites separately.' }
if ($GalleryStress -or $GalleryHd) { $GalleryOnly=$true }
if ($GalleryHd -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds=360 }
if (($DialogsOnly -and $PerformanceOnly) -or ($GalleryOnly -and ($DialogsOnly -or $PerformanceOnly))) { throw 'Choose one test suite.' }
if (!$GalleryOnly -and !$DialogsOnly -and !$PerformanceOnly -and !$FFmpeg) { $FFmpeg=(Get-Command ffmpeg.exe -CommandType Application | Select-Object -First 1).Source }
$Dotnet=(Resolve-Path -LiteralPath $Dotnet).Path
if (!$GalleryOnly -and !$DialogsOnly -and !$PerformanceOnly) { $FFmpeg=(Resolve-Path -LiteralPath $FFmpeg).Path }
if (!(Test-Path -LiteralPath $packages -PathType Container)) { throw 'Restore packages into .work/packages first. See Get-Help tests/RunShellChecks.ps1 -Full.' }
. (Join-Path $root 'build/native/Payload.ps1')
$CoreDir=(Resolve-Path -LiteralPath $CoreDir).Path
$native=Get-YumeCreamCorePayload -CoreDir $CoreDir

$temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$leaf='AnimeDesk-Shell-'+[guid]::NewGuid().ToString('N')
$run=(New-Item -ItemType Directory -Path (Join-Path $temp $leaf)).FullName
$media=Join-Path $run 'media'
$data=Join-Path $run 'profile'
$out=Join-Path $run 'bin'
$log=Join-Path $data 'verify.log'
Write-Host "Test directory: $run"

# ArgumentList preserves Unicode paths, brackets and spaces. Environment changes affect only the child.
function Invoke-ShellTestProcess([string]$File, [string[]]$Arguments, [int]$Timeout=180) {
    $info=[Diagnostics.ProcessStartInfo]::new($File)
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true
    $info.RedirectStandardError=$true
    $info.WorkingDirectory=$run
    foreach ($arg in $Arguments) { $info.ArgumentList.Add($arg) }
    $info.Environment['DOTNET_ROOT']=Split-Path -Parent $Dotnet
    $info.Environment['DOTNET_CLI_HOME']=Join-Path $run 'home'
    $info.Environment['DOTNET_CLI_TELEMETRY_OPTOUT']='1'
    $info.Environment['DOTNET_ADD_GLOBAL_TOOLS_TO_PATH']='0'
    $info.Environment['DOTNET_GENERATE_ASPNET_CERTIFICATE']='false'
    $info.Environment['DOTNET_NOLOGO']='1'
    $info.Environment['NUGET_PACKAGES']=$packages
    $info.Environment['ANIME_TEST_MEDIA']=$media
    $info.Environment['ANIME_TEST_ROOT']=$data
    if($DialogsOnly){$info.Environment['ANIME_TEST_ZOOM']="$DialogZoom"}
    $proc=[Diagnostics.Process]::Start($info)
    try {
        $stdout=$proc.StandardOutput.ReadToEndAsync()
        $stderr=$proc.StandardError.ReadToEndAsync()
        if (!$proc.WaitForExit($Timeout*1000)) {
            $proc.Kill($true)
            $proc.WaitForExit()
            throw "Timeout after $Timeout seconds running $File"
        }
        if ($proc.ExitCode -ne 0) {
            Write-Host $stdout.Result
            Write-Host $stderr.Result
            throw "$File returned exit code $($proc.ExitCode)."
        }
        if ($File -eq $Dotnet) { [IO.File]::WriteAllText((Join-Path $run 'build.log'),$stdout.Result+$stderr.Result) }
    } finally { $proc.Dispose() }
}

try {
    # Compile a private snapshot. The real project's bin, obj, lockfile and any running copy stay untouched.
    foreach ($dir in @('src','tests','media','profile')) {
        New-Item -ItemType Directory -Path (Join-Path $run $dir) | Out-Null
    }
    & "$PSScriptRoot/CopyTestSources.ps1" -Root $root -Work $run
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'GlyphAudit.cs') -Destination (Join-Path $run 'src/GlyphAudit.cs')
    $entry=if($GalleryOnly){'GalleryVerify.cs'}elseif($DialogsOnly){'DialogVerify.cs'}elseif($PerformanceOnly){'PerfVerify.cs'}else{'ShellVerify.cs'}
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $entry) -Destination (Join-Path $run 'tests/ShellVerify.cs')
    if ($GalleryOnly) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'GalleryHdChecks.cs') -Destination (Join-Path $run 'tests')
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'GalleryCodecChecks.cs') -Destination (Join-Path $run 'src')
    }
    if (!$DialogsOnly -and !$PerformanceOnly) {
        foreach ($extra in 'GalleryIntegration.cs','GalleryVisualChecks.cs') {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot $extra) -Destination (Join-Path $run 'src')
        }
    }
    Write-Host 'Building the verification app from the local package cache...'
    Invoke-ShellTestProcess $Dotnet @('build','src/AnimeDesk.csproj','--disable-build-servers','-c','Release','-o',$out,
        '-p:Verification=true',"-p:NativeCoreDir=$CoreDir",'-p:RestoreLockedMode=true','-p:NuGetAudit=false','--source',$packages)
    foreach($name in $native.Keys -like '*.dll'){
        if((Get-FileHash -LiteralPath (Join-Path $out $name)).Hash -ne $native[$name].Hash){throw "Native copy mismatch: $name"}
    }
    # Even an accidentally non-verification build will write to disposable storage.
    New-Item -ItemType File -Path (Join-Path $out 'portable.flag') -Force | Out-Null
    if ($GalleryOnly) {
        $galleryArgs=@('--verify','--quiet-left')
        if($GalleryHd){
            Invoke-ShellTestProcess (Join-Path $out 'YumeCream.exe') ($galleryArgs+'--gallery-hd') $TimeoutSeconds
            $lines=[IO.File]::ReadAllLines($log)
            if($lines[-1] -ne 'PASS GALLERY HD'){throw 'Incomplete gallery HD test.'}
            Write-Host ($lines -join [Environment]::NewLine)
            return
        }
        if($GalleryStress){$galleryArgs+='--gallery-stress'}
        foreach ($phase in 'PASS GALLERY','PASS GALLERY RESTART') {
            Invoke-ShellTestProcess (Join-Path $out 'YumeCream.exe') $galleryArgs $TimeoutSeconds
            $lines=[IO.File]::ReadAllLines($log)
            if ($lines[-1] -ne $phase) { throw 'Incomplete gallery test.' }
        }
        Write-Host ($lines -join [Environment]::NewLine)
        return
    }
    if ($PerformanceOnly) {
        foreach($marker in 'PASS SEEDED','PASS PERF') {
            Invoke-ShellTestProcess (Join-Path $out 'YumeCream.exe') @('--verify','--quiet-left') $TimeoutSeconds
            $lines=[IO.File]::ReadAllLines($log)
            if($lines[-1] -ne $marker){throw 'Incomplete performance test.'}
        }
        Write-Host ($lines -join [Environment]::NewLine)
        return
    }
    if ($DialogsOnly) {
        Invoke-ShellTestProcess (Join-Path $out 'YumeCream.exe') @('--verify','--quiet-left') $TimeoutSeconds
        $lines=[IO.File]::ReadAllLines($log)
        Write-Host ($lines -join [Environment]::NewLine)
        if ($lines[-1] -ne 'PASS' -or @($lines -match '^(浅灰|深灰) ').Count -ne 68 -or
            @($lines -match '^(浅灰|深灰) (correctTimeout|timeoutConfirm|resolvedReview): ').Count -ne 6 -or
            @($lines -match '^(浅灰|深灰) unverifiedLink: ').Count -ne 2 -or
            @($lines -match '^(浅灰|深灰) linkPreview: ').Count -ne 2 -or
            @($lines -match '^(浅灰|深灰) (correctLarge|fullPreview|correctReview|blankReview|reviewConfirm|ignoredRoot): ').Count -ne 12 -or
            @($lines -match '^(浅灰|深灰) (correctBatch|correctPreview|rootPreview|rootConflict): ').Count -ne 8 -or
            @($lines -match '^OK search inside / outside click and cleanup ').Count -ne 2 -or
            @($lines -match '^OK search selection after fade ').Count -ne 2) { throw 'Incomplete dialog checks.' }
        return
    }

    # 18 seconds each; the first clip remains well below completion at the restart checkpoint.
    $clips=[ordered]@{
        '[ANi] 潮声来信 - 01 [1080p].mkv'='testsrc2=size=1920x1080:rate=24:duration=18'
        '[ANi] 潮声来信 - 02 [1080p].mkv'='testsrc2=size=1920x1080:rate=24:duration=18,hflip'
        '山间邮局 S02E01.mp4'='testsrc2=size=1280x720:rate=24:duration=18,vflip'
    }
    foreach ($clip in $clips.GetEnumerator()) {
        Write-Host "Generating $($clip.Key)"
        Invoke-ShellTestProcess $FFmpeg @('-nostdin','-v','error','-f','lavfi','-i',$clip.Value,
            '-f','lavfi','-i','anullsrc=r=48000:cl=stereo:d=18','-c:v','libx264','-threads','4','-preset','ultrafast',
            '-crf','28','-g','24','-pix_fmt','yuv420p','-c:a','aac','-metadata:s:a:0','language=jpn',(Join-Path $media $clip.Key))
    }

    foreach ($marker in @('PASS FIRST','PASS RESTART','PASS CHECKPOINT','PASS RECOVERY')) {
        $before=if (Test-Path -LiteralPath $log) { [IO.File]::ReadAllText($log).Length } else { 0 }
        $options=@('--verify','--quiet-left')
        if ($marker -eq 'PASS CHECKPOINT') { $options+='--checkpoint' }
        if ($marker -eq 'PASS RECOVERY') { $options+='--recover' }
        Invoke-ShellTestProcess (Join-Path $out 'YumeCream.exe') $options $TimeoutSeconds
        $new=[IO.File]::ReadAllText($log).Substring($before)
        Write-Host $new.TrimEnd()
        if (($new -split '\r?\n') -notcontains $marker -or $new -match '(?m)^FAIL') { throw "Verification did not reach $marker." }
    }
} catch {
    $Keep=$true
    if (Test-Path -LiteralPath $log) { Write-Host ([IO.File]::ReadAllText($log)) }
    throw
} finally {
    if ($Keep) { Write-Host "Test data retained at $run" }
    else {
        $actual=Get-Item -LiteralPath $run
        if ($actual.FullName -ne [IO.Path]::GetFullPath((Join-Path $temp $leaf)) -or
            $actual.LinkType -or $actual.Name -notmatch '^AnimeDesk-Shell-[0-9a-f]{32}$') { throw 'Unexpected test path. Cleanup skipped.' }
        Remove-Item -LiteralPath $actual.FullName -Recurse -Force
    }
}
