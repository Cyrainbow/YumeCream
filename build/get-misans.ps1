#requires -Version 7.0
# Get the original, unmodified MiSans files from Xiaomi. No system font installation.
[CmdletBinding()] param([string]$Archive)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fonts=Join-Path $root 'src/Fonts'
. (Join-Path $PSScriptRoot 'MiSans.Resources.ps1')
$expected=Get-YumeCreamMiSansHashes
$missing=@()
foreach($f in $expected.Keys){
    $p=Join-Path $fonts $f
    if(!(Test-Path -LiteralPath $p)){$missing+=$f;continue}
    if((Get-FileHash -LiteralPath $p).Hash -ne $expected[$f]){throw "MiSans 4.009 hash mismatch. Check the original XiaoMi archive before replacing $f."}
}
if(!$missing.Count){Write-Output 'Verified MiSans 4.009 Regular, Demibold and Semibold.';return}
$source='https://hyperos.mi.com/font-download/MiSans.zip'
Write-Output 'Xiaomi MiSans license and downloads: https://hyperos.mi.com/font/zh/download/'
if(!$Archive){
    $cache=Join-Path $root '.work/font-download'
    $null=New-Item -ItemType Directory -Path $cache -Force
    $Archive=Join-Path $cache 'MiSans-4.009.zip'
    if(!(Test-Path -LiteralPath $Archive)){
        $temp=Join-Path $cache ([guid]::NewGuid().ToString('N')+'.download')
        Invoke-WebRequest -Uri $source -OutFile $temp -TimeoutSec 300
        [IO.File]::Move($temp,$Archive)
    }
}
$archivePath=(Resolve-Path -LiteralPath $Archive).Path
$zip=[IO.Compression.ZipFile]::OpenRead($archivePath)
try{
    foreach($name in $missing){
        $item=$zip.GetEntry('MiSans/ttf/'+$name)
        if(!$item -or $item.Length -gt 12MB){throw "Missing or invalid $name"}
        $stream=$item.Open()
        try{$digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}finally{$stream.Dispose()}
        if($digest -ne $expected[$name]){throw "Official package changed. Review MiSans version, license and hash for $name."}
    }
    foreach($name in $missing){
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('MiSans/ttf/'+$name),(Join-Path $fonts $name),$false)
    }
}finally{$zip.Dispose()}
Write-Output 'Verified and unpacked the original Xiaomi MiSans 4.009 TTFs for the app.'
