#requires -Version 7.0
# Measure merge, SQLite persistence, search and WPF layout on isolated synthetic libraries.
[CmdletBinding()]
param([string]$Root=(Split-Path -Parent $PSScriptRoot),[string]$Dotnet,[string]$SourceRoot,[int[]]$Sizes=@(100,1000,5000,10000),[string]$OutputRoot=[IO.Path]::GetTempPath())
$ErrorActionPreference='Stop'
if (!$IsWindows) { throw 'Windows WPF is required.' }
$Root=(Resolve-Path -LiteralPath $Root).Path
if (!$Dotnet) {
    $Dotnet=Join-Path $Root '.tools/dotnet/dotnet.exe'
    if (!(Test-Path -LiteralPath $Dotnet)) { $Dotnet=(Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source }
}
$Dotnet=(Resolve-Path -LiteralPath $Dotnet).Path
$packages=Join-Path $Root '.work/packages'
if (!(Test-Path -LiteralPath $packages -PathType Container)) { throw 'Restore packages into .work/packages first.' }
$leaf='AnimeDesk-Scale-'+[guid]::NewGuid().ToString('N')
$run=[IO.Path]::GetFullPath((Join-Path $OutputRoot $leaf))
New-Item -ItemType Directory -Path $run | Out-Null
Write-Host "Scale directory: $run"
foreach ($dir in 'src','tests','temp') { New-Item -ItemType Directory -Path (Join-Path $run $dir) | Out-Null }
$log=$null
function Invoke-ScaleProcess([string]$File,[string[]]$Arguments) {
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
    $includeInteractions=!$SourceRoot
    if(!$SourceRoot){$SourceRoot=$Root}
    Get-ChildItem -LiteralPath (Join-Path $SourceRoot 'src') | Where-Object Name -NotIn @('bin','obj','Data','native','Fonts') |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $run 'src') -Recurse }
    if(Test-Path -LiteralPath (Join-Path $SourceRoot 'src/Fonts/UiFonts.props')){
        & "$PSScriptRoot/CopyTestFonts.ps1" -Root $SourceRoot -Work $run
    } elseif(!$includeInteractions) {
        # A pre-0.2.18 reference checkout may not have any embedded resources.
        $fontDir=[IO.Directory]::CreateDirectory((Join-Path $run 'src/Fonts'))
        Get-ChildItem -LiteralPath (Join-Path $SourceRoot 'src/Fonts') -File -Filter '*.cs' |
            Copy-Item -Destination $fontDir.FullName
    } else {throw 'Missing src/Fonts/UiFonts.props'}
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ScaleVerify.cs') -Destination (Join-Path $run 'tests/ShellVerify.cs')
    if($includeInteractions){
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ScaleInteractions.cs') -Destination (Join-Path $run 'src/ScaleInteractions.cs')
    }
    Invoke-ScaleProcess $Dotnet @('build','src/AnimeDesk.csproj','--disable-build-servers','-c','Release','-o','bin',
        '-p:StartupObject=AnimeDesk.ScaleEntry','-p:Verification=true','-p:RestoreLockedMode=true','-p:NuGetAudit=false','--source',$packages)
    $entry=Join-Path $run 'bin/YumeCream.exe'
    if(!$includeInteractions -and !(Test-Path -LiteralPath $entry)){$entry=Join-Path $run 'bin/AnimeDesk.exe'}
    foreach($n in $Sizes){
        $profileDir=(New-Item -ItemType Directory -Path (Join-Path $run $n)).FullName
        $log=Join-Path $profileDir 'scale.log'
        foreach($marker in 'PASS SEED','PASS SCALE'){
            Invoke-ScaleProcess $entry @('--verify',"$n")
            $lines=[IO.File]::ReadAllLines($log)
            Write-Host ($lines -join [Environment]::NewLine)
            if($lines[-1] -ne $marker){ throw "Incomplete scale test $n" }
            if($marker -eq 'PASS SEED'){Copy-Item -LiteralPath $log -Destination (Join-Path $profileDir 'seed.log')}
        }
    }
} catch {
    if($log -and (Test-Path -LiteralPath $log)){Write-Host ([IO.File]::ReadAllText($log))}
    throw
}
