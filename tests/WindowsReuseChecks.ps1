#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$WarningPreference = 'SilentlyContinue' # Deliberate offline fallback.
. "$PSScriptRoot/../build/WindowsReuse.ps1"

# Changes to any component of the stamp force another application run.
$oldImage = $env:ImageVersion
$temp = [IO.Path]::GetTempFileName()
try {
    $env:ImageVersion = 'test'
    $head = 'b' * 40
    $merge = ('a' * 40) + ' ' + ('c' * 40) + ' ' + $head
    function git { $merge }
    $LASTEXITCODE = 0
    $reference = Get-CheckStamp $temp
    if ($reference -cnotmatch '^[0-9A-F]{64}$') { throw 'Expected a merge stamp.' }
    foreach ($part in 'a','b','c') {
        $saved = $merge
        $merge = $merge.Replace($part, 'd')
        if ((Get-CheckStamp $temp) -eq $reference) { throw 'Merge inputs ignored.' }
        $merge = $saved
    }
    $merge = $head
    if (Get-CheckStamp $temp) { throw 'Non-merge commit accepted.' }
    $merge = $saved
    $env:ImageVersion = 'other'
    if ((Get-CheckStamp $temp) -eq $reference) { throw 'Different runner accepted.' }
    $env:ImageVersion = 'test'
    Set-Content -LiteralPath $temp -Value 'changed'
    if ((Get-CheckStamp $temp) -eq $reference) { throw 'Different libraries accepted.' }
} finally {
    $env:ImageVersion = $oldImage
    Remove-Item -LiteralPath $temp
}

function Invoke-RestMethod($Uri, $Headers, $TimeoutSec) {
    if ($case -eq 'offline') { throw 'Service unavailable' }
    if ($Uri -like '*/actions/workflows/windows.yml/runs?event=pull_request&head_sha=*') {
        $run = @{ id=123; conclusion='success'; event='pull_request'; head_sha=$head
                  path='.github/workflows/windows.yml'; head_repository=@{full_name='Cyrainbow/YumeCream'}
                  run_started_at=[datetimeoffset]::UtcNow }
        switch ($case) {
            failed { $run.conclusion='failure' }
            stale { $run.run_started_at=$run.run_started_at.AddDays(-2) }
            other { $run.head_sha='d' * 40 }
            branch { $run.event='push' }
            fork { $run.head_repository.full_name='other/project' }
            workflow { $run.path='.github/workflows/other.yml' }
            missing { return @{workflow_runs=@()} }
        }
        return @{workflow_runs=@($run)}
    }
    if ($Uri -notlike '*/actions/runs/123/jobs') { throw 'Unexpected request' }
    $step = @{ name="Application and playback checks $reference"; conclusion='success' }
    $job = @{ name='Windows build, offline tests and source integrity'; conclusion='success'; steps=@($step) }
    switch ($case) {
        skipped { $step.conclusion='skipped' }
        different { $step.name+=' changed' }
        job { $job.conclusion='failure' }
        docs { $job.steps=@() }
    }
    return @{jobs=@($job)}
}

foreach ($case in 'success','offline','failed','stale','other','branch','fork','workflow','missing','skipped','different','job','docs') {
    $expected = if ($case -eq 'success') { 123 }
    if ((Find-PassedChecks -Stamp $reference -Head $head) -ne $expected) { throw "Wrong PR reuse decision ($case)" }
}
Write-Host 'PASS merge identity (6 changes) and PR evidence (13 cases)'
