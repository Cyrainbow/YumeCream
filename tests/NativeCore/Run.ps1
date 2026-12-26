#requires -Version 7.0
# Requires Windows x64, .NET 10 SDK + FFmpeg with libx264, libx265, libaom and AAC.
# From the repo root: ./tests/NativeCore/Run.ps1 -Gpu -Dll @('artifacts/local-core/bin/libmpv-2.dll', 'C:/staging/libmpv-2.dll')
# -Gpu adds silent playback on a hidden D3D11 host. Software-only checks always run first.
[CmdletBinding()]
param([string[]]$Dll = @("$PSScriptRoot/../../artifacts/local-core/bin/libmpv-2.dll"), [switch]$Gpu)
$ErrorActionPreference = 'Stop'
$libraries = foreach ($file in $Dll) { (Resolve-Path -LiteralPath $file).Path }
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$localSdk = Join-Path $root '.tools/dotnet/dotnet.exe'
$dotnet = if (Test-Path $localSdk) { $localSdk } else { (Get-Command dotnet.exe).Source }
$ffmpeg = (Get-Command -CommandType Application ffmpeg.exe | Select-Object -First 1).Source
$work = [IO.Directory]::CreateDirectory((Join-Path $root '.work/oss-qa')).FullName
$run = [IO.Directory]::CreateDirectory((Join-Path $work ([Guid]::NewGuid().ToString('N')))).FullName
Write-Host "Output $run"

function Invoke-CoreTool([string]$Program, [string[]]$Arguments, [string]$Log, [int]$Timeout = 90) {
    $start = [Diagnostics.ProcessStartInfo]::new($Program)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardError = $true
    $start.RedirectStandardOutput = $true
    $start.StandardOutputEncoding = $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $start.WorkingDirectory = $run
    foreach ($item in $Arguments) { $start.ArgumentList.Add($item) }
    $start.Environment['DOTNET_CLI_HOME'] = $work
    $start.Environment['DOTNET_GENERATE_ASPNET_CERTIFICATE'] = 'false'
    $start.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $start.Environment['DOTNET_NOLOGO'] = '1'
    $start.Environment['NUGET_PACKAGES'] = Join-Path $work 'packages'
    $start.Environment['TEMP'] = $work
    $start.Environment['TMP'] = $work
    $p = [Diagnostics.Process]::Start($start)
    try {
        $out = $p.StandardOutput.ReadToEndAsync()
        $err = $p.StandardError.ReadToEndAsync()
        $timedOut = !$p.WaitForExit($Timeout * 1000)
        if ($timedOut) {
            $p.Kill($true)
            $p.WaitForExit()
        }
        if ($Log) { Add-Content -LiteralPath $Log -Value ($out.Result + $err.Result) -Encoding utf8 }
        if ($out.Result) { Write-Host $out.Result.TrimEnd() }
        if ($err.Result) { Write-Host $err.Result.TrimEnd() }
        if ($timedOut) { throw "$Program timed out after $Timeout seconds" }
        if ($p.ExitCode) { throw "$Program exited with code $($p.ExitCode)" }
    } finally { $p.Dispose() }
}

Invoke-CoreTool $dotnet @('build', "$PSScriptRoot/NativeCore.csproj", '-c', 'Release',
    '--source', $work, '--disable-build-servers', '-p:NuGetAudit=false', '-v:q')

$inputArgs = @('-nostdin', '-v', 'error', '-f', 'lavfi', '-i', 'testsrc2=size=320x180:rate=24:duration=4',
    '-f', 'lavfi', '-i', 'sine=frequency=440:sample_rate=48000:duration=4',
    '-c:a', 'aac', '-threads:v', '2', '-g', '24')
Invoke-CoreTool $ffmpeg ($inputArgs + @('-c:v', 'libx264', '-preset', 'ultrafast', '测试 h264.mp4'))
$tenBit = $inputArgs + @('-pix_fmt', 'yuv420p10le')
Invoke-CoreTool $ffmpeg ($tenBit + @('-c:v', 'libx264', '-preset', 'ultrafast', 'hi10p.mkv'))
Invoke-CoreTool $ffmpeg ($tenBit + @('-c:v', 'libx265', '-preset', 'ultrafast', '-x265-params', 'pools=2:log-level=error', 'hevc.mkv'))
Invoke-CoreTool $ffmpeg ($tenBit + @('-c:v', 'libaom-av1', '-cpu-used', '8', '-usage', 'realtime', 'av1.mp4'))
@'
[Script Info]
ScriptType: v4.00+
PlayResX: 320
PlayResY: 180
[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: Default,Microsoft YaHei,26,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,2,0,2,5,5,10,1
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
Dialogue: 0,0:00:01.00,0:00:03.00,Default,,0,0,0,,字幕测试 ASS
'@ | Set-Content -LiteralPath (Join-Path $run '外部 字幕.ass') -Encoding utf8
@'
1
00:00:01,000 --> 00:00:03,000
字幕测试 SRT
'@ | Set-Content -LiteralPath (Join-Path $run '外部 字幕.srt') -Encoding utf8

$failures = 0
$index = 0
foreach ($library in $libraries) {
    $index++
    Write-Host "[$index] $library"
    $log = Join-Path $run "$index.log"
    Set-Content -LiteralPath $log -Value $library -Encoding utf8
    try {
        $testArgs = @("$PSScriptRoot/bin/Release/net10.0-windows/NativeCore.dll", $library, "$index")
        if ($Gpu) { $testArgs += '--gpu' }
        Invoke-CoreTool $dotnet $testArgs -Log $log
    } catch {
        Add-Content -LiteralPath $log -Value $_ -Encoding utf8
        Write-Warning $_
        $failures++
    }
}
if ($failures) { throw "$failures native core(s) failed" }
