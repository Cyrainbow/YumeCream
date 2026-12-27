#requires -Version 7.0
# Run the WPF app twice in an isolated profile, using the same core as the release.
[CmdletBinding()]
param([string]$CoreDir = "$PSScriptRoot/../../artifacts/local-core", [string]$FFmpeg, [switch]$Keep)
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

try {
    # Existing project outputs, databases and user fonts are never copied. Link the
    # playback probe through the app's existing verification-only entry point.
    foreach ($folder in 'src', 'tests') { [void][IO.Directory]::CreateDirectory((Join-Path $work $folder)) }
    $source = Join-Path $root 'src'
    foreach ($part in '.', 'Art', 'Library', 'Metadata', 'Playback') {
        $to = [IO.Directory]::CreateDirectory((Join-Path $work "src/$part")).FullName
        Get-ChildItem -LiteralPath (Join-Path $source $part) -File |
            Where-Object { $_.Extension -in '.cs', '.xaml', '.csproj', '.manifest', '.props', '.ico' -or $_.Name -eq 'packages.lock.json' } |
            ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $to }
    }
    & "$root/tests/CopyTestFonts.ps1" -Root $root -Work $work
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
    "1`n00:00:00,000 --> 00:00:29,900`nSECOND subtitle`n" | Set-Content -LiteralPath "$name.en.srt" -Encoding utf8

    foreach ($phase in 'first', 'restart') {
        $info = [Diagnostics.ProcessStartInfo]::new("$out/YumeCream.exe")
        $info.UseShellExecute = $false
        $info.WorkingDirectory = $out
        $info.ArgumentList.Add('--verify')
        $info.ArgumentList.Add('--quiet-left')
        $info.Environment['ANIME_TEST_ROOT'] = $profileDir
        $info.Environment['DOTNET_ROOT'] = Split-Path -Parent $dotnet
        $info.Environment['YC_TEST_PHASE'] = $phase
        $app = [Diagnostics.Process]::Start($info)
        try {
            if (!$app.WaitForExit(180000)) {
                $app.Kill($true)
                $app.WaitForExit()
                throw "Timeout in bundled playback ($phase)."
            }
            if ($app.ExitCode -or !(Test-Path -LiteralPath $log) -or
                (Get-Content -LiteralPath $log -Tail 1) -ne "PASS $phase") { throw "Bundled playback failed ($phase)." }
        } finally { $app.Dispose() }
    }
} finally {
    if (Test-Path -LiteralPath $log) { Write-Host ([IO.File]::ReadAllText($log)) }
    if ($Keep) { Write-Host "Retained isolated playback test in $work" }
    elseif ([IO.Path]::GetFullPath($work) -eq (Join-Path $workspace $leaf) -and $leaf -match '^ci-runtime-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
