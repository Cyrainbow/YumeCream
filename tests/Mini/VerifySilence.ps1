#requires -Version 7.0
<#
.SYNOPSIS
    Check the independent mini player against all active Windows render endpoints.
.EXAMPLE
    ./tests/Mini/VerifySilence.ps1 -Cycles 60
.EXAMPLE
    ./tests/Mini/VerifySilence.ps1 -Executable ./artifacts/preview/YumeCream/YumeCream.Mini.exe -Cycles 60
.NOTES
    Run on an interactive Windows x64 desktop with a working audio endpoint, .NET 10 SDK,
    the project's verified native build and FFmpeg (libx264, AAC, FLAC, volumedetect).
    For extracted packages use the same checkout, SDK and core that produced the package.
    No device or volume settings are changed. The control creates, but never starts, a
    non-persistent WASAPI client. Endpoint changes invalidate the run. A pass concerns
    audio sessions of the tested processes, not physical sound levels or other applications.
#>
[CmdletBinding()]
param(
    [string]$Executable,
    [ValidateRange(1,100)][int]$Cycles=6,
    [string]$CoreDir="$PSScriptRoot/../../artifacts/local-core",
    [string]$FFmpeg
)
$ErrorActionPreference='Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Requires Windows x64.' }
$root=(Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
$dotnet=Join-Path $root '.tools/dotnet/dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet=(Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source }
if (!$FFmpeg) { $FFmpeg=(Get-Command ffmpeg.exe -CommandType Application | Select-Object -First 1).Source }
$FFmpeg=(Resolve-Path -LiteralPath $FFmpeg).Path
$CoreDir=(Resolve-Path -LiteralPath $CoreDir).Path
. "$root/build/native/Payload.ps1"
$native=Get-YumeCreamCorePayload -CoreDir $CoreDir
if ($Executable) {
    $entry=Get-Item -LiteralPath $Executable
    if ($entry.Name -cne 'YumeCream.Mini.exe' -or $entry.PSIsContainer) { throw 'Expected YumeCream.Mini.exe.' }
}
$workspace=[IO.Directory]::CreateDirectory("$root/.work").FullName
$leaf='mini-silence-'+[guid]::NewGuid().ToString('N')
$run=(New-Item -ItemType Directory -Path (Join-Path $workspace $leaf)).FullName
$utf8=[Text.UTF8Encoding]::new($false,$true)

function Start-TestProcess([string]$File,[string[]]$Arguments) {
    $info=[Diagnostics.ProcessStartInfo]::new($File)
    $info.WorkingDirectory=$run
    $info.CreateNoWindow=$true
    $info.UseShellExecute=$false
    $info.RedirectStandardInput=$info.RedirectStandardOutput=$info.RedirectStandardError=$true
    $info.StandardInputEncoding=$info.StandardOutputEncoding=$info.StandardErrorEncoding=$utf8
    $info.Environment['DOTNET_ROOT_X64']=Split-Path -Parent $dotnet
    $info.Environment['DOTNET_CLI_HOME']=$run
    $info.Environment['DOTNET_NOLOGO']='1'
    $info.Environment['DOTNET_CLI_TELEMETRY_OPTOUT']='1'
    $info.Environment['DOTNET_GENERATE_ASPNET_CERTIFICATE']='false'
    $info.Environment['NUGET_PACKAGES']="$run/packages"
    foreach ($a in $Arguments) { $info.ArgumentList.Add($a) }
    [Diagnostics.Process]::Start($info)
}
function Close-TestProcess($Process) {
    if (!$Process) { return }
    try {
        if (!$Process.HasExited) {
            $Process.StandardInput.Close()
            if (!$Process.WaitForExit(3000)) { $Process.Kill($true); $Process.WaitForExit() }
        }
    } finally { $Process.Dispose() }
}
function Invoke-TestTool([string]$File,[string[]]$Arguments) {
    $p=Start-TestProcess $File $Arguments
    try {
        $out=$p.StandardOutput.ReadToEndAsync()
        $err=$p.StandardError.ReadToEndAsync()
        if (!$p.WaitForExit(90000)) { throw "Timeout running $([IO.Path]::GetFileName($File))" }
        if ($p.ExitCode) { throw "Tool failed: $([IO.Path]::GetFileName($File)) ($($p.ExitCode))" }
        $err.Result
    } finally { Close-TestProcess $p }
}
function Build-TestInputs {
    $options=@('-c','Release','--source',$run,'--disable-build-servers','-p:NuGetAudit=false','-v:q','--artifacts-path',"$run/build")
    $null=Invoke-TestTool $dotnet (@('build',"$PSScriptRoot/AudioObserver.csproj",'-o',"$run/watch")+$options)
    $null=Invoke-TestTool $dotnet (@('build',"$root/mini/YumeCream.Mini.csproj",'-r','win-x64','-p:SelfContained=false',
        '-p:Verification=false',"-p:NativeCoreDir=$CoreDir",'-o',"$run/local")+$options)

    # Use only reviewed files. Do not launch an arbitrary binary next to a user profile.
    # Copy the supplied package bytes to a clean directory and compare to a fresh build.
    $from=if ($Executable) { $entry.Directory.FullName } else { "$run/local" }
    [void][IO.Directory]::CreateDirectory("$run/app")
    $files=@('YumeCream.Mini.exe','YumeCream.Mini.dll','YumeCream.Mini.deps.json','YumeCream.Mini.runtimeconfig.json')
    $files+=@($native.Keys | Where-Object { $_.EndsWith('.dll') })
    foreach ($name in $files) {
        $expected=if ($native.ContainsKey($name)) { $native[$name].Hash } else { (Get-FileHash -LiteralPath "$run/local/$name").Hash }
        $item=Get-Item -LiteralPath (Join-Path $from $name)
        if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "Unexpected link: $name" }
        [IO.File]::Copy($item.FullName,"$run/app/$name")
        if ((Get-FileHash -LiteralPath "$run/app/$name").Hash -ne $expected) {
            throw "Unverified $name. Rebuild with matching source, SDK and native core."
        }
    }
}
function New-TestMedia {
    $common=@('-nostdin','-hide_banner','-v','error','-n','-f','lavfi','-i','testsrc2=size=640x360:rate=24:duration=8')
    $video=@('-c:v','libx264','-pix_fmt','yuv420p','-preset','ultrafast','-crf','24','-g','24','-threads:v','3')
    $null=Invoke-TestTool $FFmpeg ($common+@('-f','lavfi','-i','anullsrc=r=48000:cl=stereo:d=2')+$video+
        @('-c:a','aac','-t','2','silent.mkv'))
    $null=Invoke-TestTool $FFmpeg (@('-nostdin','-hide_banner','-v','error','-n','-f','lavfi',
        '-i','testsrc2=size=640x360:rate=1:duration=5')+$video+@('-an','sparse.mkv'))
    $null=Invoke-TestTool $FFmpeg ($common+@('-f','lavfi','-i','sine=frequency=997:sample_rate=48000:duration=8',
        '-f','lavfi','-i','sine=frequency=1733:sample_rate=44100:duration=8','-map','0:v','-map','1:a','-map','2:a')+
        $video+@('-c:a:0','aac','-c:a:1','flac','-ac:a:1','2','dual.mkv'))
    foreach ($channel in 0,1) {
        $measure=Invoke-TestTool $FFmpeg @('-nostdin','-hide_banner','-i','dual.mkv','-map',"0:a:$channel",'-af','volumedetect','-f','null','-')
        if ($measure -notmatch 'max_volume: ([-.0-9]+) dB' -or [double]$Matches[1] -lt -35) { throw 'Expected a nonzero source signal.' }
    }
    $null=Invoke-TestTool $FFmpeg @('-nostdin','-v','error','-n','-i','dual.mkv','-map','0','-t','1.4','-c','copy','short.mkv')
    $null=Invoke-TestTool $FFmpeg @('-nostdin','-v','error','-n','-i','dual.mkv','-map','0:v:0','-t','4','-c','copy','video.mkv')
    foreach ($file in $sub,$eng) { [IO.File]::WriteAllLines($file,@('1','00:00:00,000 --> 00:00:07,900','SUBTITLE','')) }
}
function Send-MiniCommand([string]$Kind,[object]$Clip=$null) {
    $payload=@{Kind=$Kind;Version=1}
    if ($Clip) {
        $payload.Clip=$Clip
        # With no saved coordinates the production window uses the leftmost screen.
        $payload.Settings=@{Width=232;Opacity=.28;Edge='off';ResumeOnShow=($scenario -eq 'resume');SubtitleScale=1}
    }
    $child.StandardInput.WriteLine((ConvertTo-Json $payload -Compress -Depth 5))
    $child.StandardInput.Flush()
}
function Open-MiniClip([int]$Index,[string]$File,[double]$Start=0,[switch]$Auto,[switch]$NoSub,[switch]$Preferred,[double]$Speed=1.5) {
    $clip=@{Index=$Index;Path=(Join-Path $run $File);Start=$Start;Playing=$true;Speed=$Speed;Software=($scenario -eq 'resume');
        AutoNext=[bool]$Auto;HasNext=[bool]$Auto;Subtitles=@($sub,$eng);Preferred='';SubHidden=$false;Delay=0.0}
    if ($NoSub) { $clip.Subtitles=@() }
    if ($Preferred) { $clip.Preferred=$eng }
    Send-MiniCommand open $clip
}
function Receive-MiniEvent([string]$Kind,[int]$Index=-1) {
    $clock=[Diagnostics.Stopwatch]::StartNew()
    do {
        $timeout=[TimeSpan]::FromMilliseconds([Math]::Max(1,15000-$clock.ElapsedMilliseconds))
        $line=$child.StandardOutput.ReadLineAsync().WaitAsync($timeout).GetAwaiter().GetResult()
        if (!$line) { throw "EOF waiting for $Kind" }
        $evt=$line | ConvertFrom-Json
        if ($evt.Kind -eq 'error') { throw "Mini failed while expecting $Kind" }
        if ($evt.Kind -eq $Kind -and ($Index -lt 0 -or $evt.Index -eq $Index)) { return $evt }
    } while ($clock.ElapsedMilliseconds -lt 15000)
    throw "Event timeout: $Kind"
}
function Invoke-MiniScenario {
    $null=Receive-MiniEvent ready
    switch ($scenario) {
        'silent' {
            # Stop before ever sending the nonzero sample if the executable opens
            # a device even for a silent AAC stream.
            Open-MiniClip 0 silent.mkv -NoSub
            $loaded=Receive-MiniEvent loaded 0
            $later=Receive-MiniEvent progress 0
            if (!$loaded.Playing -or $later.Position -lt .2) { throw 'Silent preflight stalled' }
            # The first one-second frame should last four seconds even when
            # replacing a faster clip. Include startup and allow scheduling jitter.
            $elapsed=[Diagnostics.Stopwatch]::StartNew()
            Open-MiniClip 7 sparse.mkv -NoSub -Speed .25
            $first=Receive-MiniEvent loaded 7
            do { $later=Receive-MiniEvent progress 7 }
            while ($later.Position -lt .5 -and $elapsed.Elapsed.TotalSeconds -lt 15)
            if (!$first.Playing -or $later.Speed -ne .25 -or $later.Position -lt .5 -or $elapsed.Elapsed.TotalSeconds -lt 2.5) {
                throw 'Sparse first frame did not play at the requested speed'
            }
            Send-MiniCommand shutdown
            $null=Receive-MiniEvent shutdown
        }
        'paused' {
            Open-MiniClip 1 short.mkv -Auto
            if (!(Receive-MiniEvent loaded 1).Playing) { throw 'Short episode never played' }
            if (!(Receive-MiniEvent ended 1).Ended) { throw 'Unexpected end signal' }
            $null=Receive-MiniEvent next 1
            Open-MiniClip 2 dual.mkv 1.5 -Preferred
            $loaded=Receive-MiniEvent loaded 2
            if (!$loaded.Playing -or [Math]::Abs(1.5-$loaded.Position) -gt .18) { throw 'Resume point not retained' }
            $later=Receive-MiniEvent progress 2
            if (!$later.Playing -or $later.Position -lt 2) { throw "Dual track playback stalled at $($later.Position)s (playing=$($later.Playing))" }
            if ($later.Preferred -ne $eng) { throw "Explicit subtitle not active (default=$($later.Preferred -eq $sub), selected=$([bool]$later.Preferred))" }
            for ($i=0;$i -lt $Cycles;$i++) {
                Send-MiniCommand hide
                if ((Receive-MiniEvent hidden 2).Playing) { throw 'Hidden but not paused' }
                Send-MiniCommand show
                $shown=Receive-MiniEvent progress 2
                if ($shown.Playing) { throw 'Resumed without opt-in' }
            }
            $still=Receive-MiniEvent progress 2
            if ($still.Playing -or [Math]::Abs($still.Position-$shown.Position) -gt .15) { throw 'Position drifted while paused' }
            Open-MiniClip 3 video.mkv .2 -NoSub
            $null=Receive-MiniEvent loaded 3
            $later=Receive-MiniEvent progress 3
            if (!$later.Playing -or $later.Position -lt .6 -or $later.Preferred) { throw 'State leaked into next video' }
            Send-MiniCommand shutdown
            $null=Receive-MiniEvent shutdown
        }
        'resume' {
            Open-MiniClip 4 dual.mkv .5
            $null=Receive-MiniEvent loaded 4
            if ((Receive-MiniEvent progress 4).Preferred -ne $sub) { throw 'Default subtitle preference wrong' }
            Send-MiniCommand hide
            $hidden=Receive-MiniEvent hidden 4
            Send-MiniCommand show
            $shown=Receive-MiniEvent progress 4
            $later=Receive-MiniEvent progress 4
            if ($hidden.Playing -or !$shown.Playing -or !$later.Playing -or $later.Position -le $shown.Position) { throw 'Resume opt-in failed' }
            $child.StandardInput.Close()
        }
        'hideLoading' {
            Open-MiniClip 5 dual.mkv 1.5
            Send-MiniCommand hide
            $hidden=Receive-MiniEvent hidden 5
            $loaded=Receive-MiniEvent loaded 5
            Send-MiniCommand show
            $shown=Receive-MiniEvent progress 5
            if ($hidden.Playing -or $loaded.Playing -or $shown.Playing) { throw 'Late FileLoaded resumed playback' }
            Send-MiniCommand hide
            $null=Receive-MiniEvent hidden 5
            $child.StandardInput.Close()
        }
        'badInput' {
            Open-MiniClip 6 dual.mkv
            $null=Receive-MiniEvent loaded 6
            $child.StandardInput.WriteLine('{malformed')
            $child.StandardInput.Flush()
        }
    }
}

function Invoke-AudioCheck([string]$Scenario) {
    $control=$Scenario -eq 'positive'
    $child=$monitor=$null
    try {
        $child=if ($control) { Start-TestProcess $watch @('--positive') } else { Start-TestProcess $exe @('--stdio-v1') }
        $childError=$child.StandardError.ReadToEndAsync()
        $monitor=Start-TestProcess $watch @("$($child.Id)")
        $monitorError=$monitor.StandardError.ReadToEndAsync()
        $ready=$monitor.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        if ($ready -ne 'ready') { throw 'Incomplete audio coverage. Check the active Windows playback endpoints.' }
        if ($control) {
            $child.StandardInput.WriteLine('go')
            $child.StandardInput.Flush()
        } else { Invoke-MiniScenario }
        if (!$child.WaitForExit(8000) -or $child.ExitCode) { throw "Unexpected child exit or timeout in $Scenario" }
        # Keep notifications and enumeration active until after the target exits.
        $monitor.StandardInput.Close()
        if (!$monitor.WaitForExit(6000)) { throw 'Audio observer timeout' }
        $audit=$monitor.StandardOutput.ReadToEnd() | ConvertFrom-Json
        if (!$audit.coverageComplete -or $audit.errorCount -or !$audit.polls -or !$audit.minActiveEndpoints) {
            throw "Audio observation incomplete in $Scenario. Repeat with stable endpoints."
        }
        if ($control) {
            if ($monitor.ExitCode -ne 2 -or !$audit.uniqueTargetSessions -or !$audit.notificationHits -or !$audit.enumerationHits -or $audit.activeHits) {
                throw 'Observer failed to detect an inactive control session by both notification and enumeration.'
            }
            Write-Host 'PASS observer control: inactive session detected, never started.'
        } else {
            if ($monitor.ExitCode -or $audit.uniqueTargetSessions -or $audit.notificationHits -or $audit.enumerationHits -or $audit.activeHits) {
                throw "Unexpected session or observer failure in $Scenario"
            }
            Write-Host "PASS $Scenario, $($audit.activeEndpointsAtStart) render endpoints, $($audit.polls) polls, 0 mini sessions."
            return $audit.polls
        }
    } finally {
        try { Close-TestProcess $child } finally { Close-TestProcess $monitor }
    }
}

try {
    $watch="$run/watch/AudioObserver.exe"
    $exe="$run/app/YumeCream.Mini.exe"
    $sub=Join-Path $run '简日双语.scjp.srt'
    $eng=Join-Path $run '英文.en.srt'
    Build-TestInputs
    New-TestMedia
    Invoke-AudioCheck positive
    $polls=0
    foreach ($case in 'silent','paused','resume','hideLoading','badInput') {
        $polls+=Invoke-AudioCheck $case
    }
    Write-Host "PASS mini silence: 5 processes, $Cycles hide/restore cycles, $polls polls, 0 audio sessions."
} finally {
    if ([IO.Path]::GetFullPath($run) -eq (Join-Path $workspace $leaf) -and $leaf -match '^mini-silence-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $run -Recurse -Force
    }
}
