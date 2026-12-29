#requires -Version 7.0
# Run the WPF app and companion in an isolated profile, using the same core as the release.
[CmdletBinding()]
param([string]$CoreDir = "$PSScriptRoot/../../artifacts/local-core", [string]$FFmpeg, [switch]$Keep,
      [scriptblock]$BeforePlayback)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Bundled playback requires Windows x64.' }
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$dotnet = Join-Path $root '.tools/dotnet/dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source }
if (!$FFmpeg) { $FFmpeg = (Get-Command ffmpeg.exe -CommandType Application | Select-Object -First 1).Source }
$FFmpeg = (Resolve-Path -LiteralPath $FFmpeg).Path
$CoreDir = (Resolve-Path -LiteralPath $CoreDir).Path
. "$root/build/native/Payload.ps1"
$native = Get-YumeCreamCorePayload -CoreDir $CoreDir
$workspace = [IO.Directory]::CreateDirectory((Join-Path $root '.work')).FullName
$leaf = 'ci-runtime-' + [Guid]::NewGuid().ToString('N')
$work = (New-Item -ItemType Directory -Path (Join-Path $workspace $leaf)).FullName
$out = Join-Path $work 'app'
$profileDir = Join-Path $out 'profile'
$media = Join-Path $out 'fixture'
$log = Join-Path $profileDir 'verify.log'
$identityProfile = Join-Path $out 'identity-profile'
$identityLog = Join-Path $identityProfile 'verify.log'

try {
    # Existing project outputs, databases and user fonts are never copied. Link the
    # playback probe through the app's existing verification-only entry point.
    [void][IO.Directory]::CreateDirectory("$work/tests")
    & "$root/tests/CopyTestSources.ps1" -Root $root -Work $work -IncludeMini
    Copy-Item -LiteralPath "$root/tests/Playback/BundledPlayback.cs" -Destination "$work/tests/ShellVerify.cs"
    Copy-Item -LiteralPath "$root/tests/Playback/SubtitleChecks.cs" -Destination "$work/src/Playback/SubtitleChecks.cs"
    $buildArgs = @('build', "$work/src/AnimeDesk.csproj", '--disable-build-servers', '-c', 'Release', '-o', $out,
        '-p:Verification=true', "-p:NativeCoreDir=$CoreDir", '-p:RestoreLockedMode=true', '-p:NuGetAudit=false')
    if (Test-Path -LiteralPath "$root/.work/packages/microsoft.data.sqlite") {
        $buildArgs += @('--source', "$root/.work/packages", "-p:RestorePackagesPath=$root/.work/packages")
    }
    & $dotnet @buildArgs
    if ($LASTEXITCODE) { throw 'Playback verification build failed.' }
    foreach ($name in $native.Keys) {
        if ($name.EndsWith('.dll') -and (Get-FileHash -LiteralPath "$out/$name").Hash -ne $native[$name].Hash) {
            throw "Wrong playback DLL: $name"
        }
    }
    [void](New-Item -ItemType File -Path "$out/portable.flag")
    [void][IO.Directory]::CreateDirectory($media)
    $name = Join-Path $media '星海来信 S01E02'
    & $FFmpeg -nostdin -v error -f lavfi -i 'testsrc2=size=960x300:rate=24:duration=30,pad=960:540:0:0' `
        -f lavfi -i 'anullsrc=r=48000:cl=stereo:d=30' -c:v libx264 -threads 3 -preset ultrafast -crf 24 -g 24 `
        -pix_fmt yuv420p -c:a aac "$name.mkv"
    if ($LASTEXITCODE) { throw 'Could not generate the playback fixture.' }
    & $FFmpeg -nostdin -v error -i "$name.mkv" -t 2.5 -c copy (Join-Path $media '星海来信 S01E01.mkv')
    if ($LASTEXITCODE) { throw 'Could not generate the short first episode.' }
    "1`n00:00:00,000 --> 00:00:29,900`nFIRST subtitle`n" | Set-Content -LiteralPath "$name.ScJp.srt" -Encoding utf8
    "1`n00:00:00,000 --> 00:00:29,900`nPlain simplified`n" | Set-Content -LiteralPath "$name.chs.srt" -Encoding utf8
    "1`n00:00:00,000 --> 00:00:29,900`nTraditional bilingual`n" | Set-Content -LiteralPath "$name.tcjp.srt" -Encoding utf8
    "1`n00:00:00,000 --> 00:00:29,900`nWrong episode`n" | Set-Content -LiteralPath "$name.SP01.scjp.srt" -Encoding utf8
    "1`n00:00:00,000 --> 00:00:29,900`nWrong movie`n" | Set-Content -LiteralPath "$name.剧场版.scjp.srt" -Encoding utf8
    "1`n00:00:00,000 --> 00:00:29,900`nWrong recap`n" | Set-Content -LiteralPath "$name.总集篇.scjp.srt" -Encoding utf8
    "1`n00:00:00,000 --> 00:00:29,900`nSECOND subtitle`n" | Set-Content -LiteralPath "$name.en.srt" -Encoding utf8

    # Two different, decodable raw video streams with the same container size.
    # The probe swaps only its own episode 2 after the player has built the queue.
    $identityMedia = [IO.Directory]::CreateDirectory((Join-Path $out 'identity-fixture')).FullName
    foreach ($episode in 1, 2) {
        $color = if ($episode -eq 1) { 'blue' } else { 'red' }
        & $FFmpeg -nostdin -v error -f lavfi -i "color=c=${color}:size=160x96:rate=12:duration=20" `
            -c:v rawvideo -threads:v 1 -pix_fmt yuv420p (Join-Path $identityMedia "切集校验 S01E0$episode.avi")
        if ($LASTEXITCODE) { throw 'Could not generate the queue identity fixtures.' }
    }

    if ($BeforePlayback) { & $BeforePlayback }
    foreach ($phase in 'first', 'restart', 'mini', 'mini-restart', 'identity') {
        $phaseProfile = if ($phase -eq 'identity') { $identityProfile } else { $profileDir }
        $phaseLog = Join-Path $phaseProfile 'verify.log'
        $info = [Diagnostics.ProcessStartInfo]::new("$out/YumeCream.exe")
        $info.UseShellExecute = $false
        $info.WorkingDirectory = $out
        $info.ArgumentList.Add('--verify')
        $info.ArgumentList.Add('--quiet-left')
        $info.Environment['ANIME_TEST_ROOT'] = $phaseProfile
        $info.Environment['DOTNET_ROOT'] = Split-Path -Parent $dotnet
        $info.Environment['YC_TEST_PHASE'] = $phase
        $app = [Diagnostics.Process]::Start($info)
        try {
            if (!$app.WaitForExit(180000)) {
                $app.Kill($true)
                $app.WaitForExit()
                throw "Timeout in bundled playback ($phase)."
            }
            if ($app.ExitCode -or !(Test-Path -LiteralPath $phaseLog) -or
                (Get-Content -LiteralPath $phaseLog -Tail 1) -ne "PASS $phase") { throw "Bundled playback failed ($phase)." }
        } finally { $app.Dispose() }
    }
} finally {
    if (Test-Path -LiteralPath $log) { Write-Host ([IO.File]::ReadAllText($log)) }
    if (Test-Path -LiteralPath $identityLog) { Write-Host ([IO.File]::ReadAllText($identityLog)) }
    if ($Keep) { Write-Host "Retained isolated playback test in $work" }
    elseif ([IO.Path]::GetFullPath($work) -eq (Join-Path $workspace $leaf) -and $leaf -match '^ci-runtime-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
