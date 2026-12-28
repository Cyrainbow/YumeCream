#requires -Version 7.0
[CmdletBinding()]
param([string]$CoreDir)
$ErrorActionPreference = 'Stop'
$WarningPreference = 'SilentlyContinue' # Deliberate offline and corruption fallbacks.
. "$PSScriptRoot/../build/WindowsCore.ps1"

# No token, runner cache or GitHub connection is needed.
$prefix = 'yc-win2025-x64-v1-' + ('a' * 64) + '-'
$key = $prefix + ('b' * 64) + '-123-1'
function Invoke-RestMethod($Uri, $Headers, $TimeoutSec) {
    if ($case -eq 'offline') { throw 'Cache service unavailable' }
    if ($Uri -like '*/actions/caches?ref=refs%2Fheads%2Fmain&key=*') {
        $entry = @{ ref='refs/heads/main'; key=$key }
        switch ($case) {
            pr { $entry.ref = 'refs/pull/10/merge' }
            inputs { $entry.key = $key.Replace('aaaa', 'cccc') }
            partial { $entry.key += '-more' }
            miss { return @{ actions_caches=@() } }
        }
        return @{ actions_caches=@($entry) }
    }
    if ($Uri -notlike '*/actions/runs/123/attempts/1') { throw 'Unexpected cache query' }
    $run = @{ path='.github/workflows/windows.yml'; head_branch='main'; event='push'
              repository=@{full_name='Cyrainbow/YumeCream'}; conclusion='success' }
    switch ($case) {
        other { $run.repository.full_name='other/project' }
        branch { $run.head_branch='other' }
        job { $run.path='.github/workflows/other.yml' }
        failed { $run.conclusion='failure' }
        open { $run.conclusion=$null }
        pull { $run.event='pull_request' }
        manual { $run.event='workflow_dispatch' }
        weekly { $run.event='schedule' }
    }
    return $run
}

foreach ($case in 'push','manual','weekly','offline','miss','pr','inputs','partial','other','branch','job','failed','open','pull') {
    $found = Find-VerifiedCore -Prefix $prefix
    $expected = if ($case -in 'push','manual','weekly') { $key }
    if ($found -cne $expected) { throw "Wrong cache decision ($case)" }
}
Write-Host 'PASS native cache provenance (14 cases)'

if (!$CoreDir) { return }
$root = [IO.Directory]::CreateTempSubdirectory('yc-core-').FullName
try {
    $zip = "$root/native.zip"
    $hash = Export-VerifiedCore -Directory (Resolve-Path -LiteralPath $CoreDir).Path -Archive $zip
    if (!(Import-VerifiedCore $zip $hash "$root/copied")) { throw 'Verified cache rejected.' }
    function Assert-Rejected($Digest) {
        if ((Import-VerifiedCore $zip $Digest "$root/bad") -or (Test-Path -LiteralPath "$root/bad")) {
            throw 'Rejected cache reached the build directory.'
        }
    }
    Assert-Rejected ('0' * 64)
    # Even a matching archive hash cannot override an invalid DLL manifest.
    Add-Content -LiteralPath "$root/copied/bin/libmpv-2.dll" -Value 'invalid'
    Remove-Item -LiteralPath $zip
    [IO.Compression.ZipFile]::CreateFromDirectory("$root/copied", $zip, 'NoCompression', $false)
    Assert-Rejected (Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant()
    Write-Host 'PASS native cache round trip, archive and DLL rejection'
} finally { Remove-Item -LiteralPath $root -Recurse -Force }
