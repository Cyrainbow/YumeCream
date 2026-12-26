# Generates a private, silent-test fixture set. Requires a full ffmpeg build with libx264, libx265 and libaom.
# -Long returns a 90-minute video path for PlaybackChecks --long <video> <evidence-directory>.
# -Capture returns a numbered 1080p fixture folder for PlaybackChecks --capture <folder> <evidence-directory>.
[CmdletBinding()]
param([switch] $Long, [string] $OutputDir = $env:TEMP, [switch] $Capture)
$ErrorActionPreference = 'Stop'
if ($Capture -and $Long) { throw 'Choose -Capture or -Long.' }
$encoder=(Get-Command -CommandType Application ffmpeg.exe | Select-Object -First 1).Source
$dest=Join-Path ([IO.Path]::GetFullPath($OutputDir)) ('AnimeDesk-fixtures-'+[Guid]::NewGuid().ToString('N'))
$null=[IO.Directory]::CreateDirectory($dest)
if($Capture) {
    # Eight blocks encode the zero-based frame number LSB first. Alternating
    # one-pixel lines detect a screen capture resampled to the source size.
    $layers=@(
        "drawtext=fontfile='segoeui.ttf':text='Frame %{n}':fontcolor=white:fontsize=110:x=128:y=403"
        for($bit=0;$bit -lt 8;$bit++) {
            "drawbox=x=$(128+100*$bit):y=152:w=76:h=76:color=white:t=fill:enable='mod(floor(n/$(1 -shl $bit)),2)'"
        }
        for($line=0;$line -lt 20;$line++) {
            "drawbox=x=$(1344+2*$line):y=152:w=1:h=76:color=white:t=fill"
        }
    )
    Push-Location -LiteralPath ([Environment]::GetFolderPath('Fonts'))
    try {
        & $encoder -nostdin -v error -f lavfi -i 'color=c=0x24364b:s=1920x1080:r=24:d=6' -vf ($layers -join ',') -an -c:v libx264 -threads 3 -preset veryfast -crf 13 -g 48 (Join-Path $dest 'frame-check.mkv')
        if($LASTEXITCODE){throw 'Failed to generate numbered 1080p video'}
    } finally {Pop-Location}
    @'
1
00:00:01,000 --> 00:00:04,750
YumeCream  外挂字幕  SRT
'@ | Set-Content -LiteralPath (Join-Path $dest '字幕 样例.srt') -Encoding utf8
    @'
[Script Info]
ScriptType: v4.00+
PlayResX: 1920
PlayResY: 1080
[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: Default,Microsoft YaHei,72,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,3,0,2,20,20,40,1
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
Dialogue: 0,0:00:01.00,0:00:04.75,Default,,0,0,0,,{\pos(960,774)}YumeCream  外挂字幕  ASS
'@ | Set-Content -LiteralPath (Join-Path $dest '字幕 样例.ass') -Encoding utf8
    Write-Output $dest
    return
}
if($Long) {
    $media=Join-Path $dest 'elapsed90.mkv'
    & $encoder -nostdin -v error -f lavfi -i 'testsrc=size=320x180:rate=1:duration=5400' -an -pix_fmt yuv420p -c:v libx264 -preset ultrafast -threads 2 -g 10 $media
    if($LASTEXITCODE -ne 0){ throw 'Failed 90-minute fixture' }
    Write-Output $media
    return
}
Push-Location -LiteralPath $dest
try {
    @'
[Script Info]
ScriptType: v4.00+
PlayResX: 1920
PlayResY: 1080
[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Effect, Text
Style: Default,Microsoft YaHei,78,&H00FFFFFF,&H000000FF,&H00000000,&H40000000,0,0,0,0,100,100,0,0,1,4,1,2,20,20,80,1
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
Dialogue: 0,0:00:00.30,0:00:14.50,Default,,0,0,0,,{\c&H00FFFF&\bord5}简体中文　{\c&HFFFFFF&}内嵌字幕测试
Dialogue: 1,0:00:00.20,0:00:14.50,Default,,0,0,0,,{\move(380,200,1500,200)\c&HFFCCCC&}动态字幕
'@ | Set-Content -Encoding utf8 .\test.ass
    @'
1
00:00:00,200 --> 00:00:14,700
繁體中文　外掛字幕測試
'@ | Set-Content -Encoding utf8 '.\外部 字幕.srt'

    & $encoder -nostdin -v error -f lavfi -i 'testsrc2=size=1920x1080:rate=24:duration=15' -f lavfi -i 'sine=frequency=330:duration=15' -f lavfi -i 'sine=frequency=440:duration=15' -i test.ass -map 0:v -map 1:a -map 2:a -map 3:s -c:v libx264 -threads 5 -preset ultrafast -crf 23 -g 24 -c:a aac -c:s ass -metadata:s:a:0 language=chi -metadata:s:a:1 language=jpn -metadata:s:s:0 language=chi '片源 测试 01.mkv'
    if($LASTEXITCODE -ne 0){ throw "Failed H.264 fixture" }
    & $encoder -nostdin -v error -f lavfi -i 'testsrc2=size=3840x2160:rate=24:duration=5' -pix_fmt yuv420p10le -c:v libx265 -x265-params 'pools=4:log-level=error' -preset ultrafast -crf 26 hevc10-4k.mkv
    if($LASTEXITCODE -ne 0){ throw "Failed HEVC fixture" }
    & $encoder -nostdin -v error -f lavfi -i 'testsrc2=size=1920x1080:rate=24:duration=5' -pix_fmt yuv420p10le -c:v libaom-av1 -threads 5 -cpu-used 8 -usage realtime -crf 36 av1-main10.mp4
    if($LASTEXITCODE -ne 0){ throw "Failed AV1 fixture" }
    & $encoder -nostdin -v error -f lavfi -i 'testsrc2=size=1920x1080:rate=24:duration=5' -pix_fmt yuv420p10le -c:v libx264 -threads 5 -preset ultrafast -crf 23 hi10p.mkv
    if($LASTEXITCODE -ne 0){ throw "Failed Hi10P fixture" }
} finally {
    Pop-Location
}
Write-Output $dest
