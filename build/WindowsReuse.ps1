#requires -Version 7.0
# Identify the actual tested tree, both parents, native binaries and runner.
# A GitHub merge commit has a different commit ID from the PR test merge.
function Get-CheckStamp {
    param([string]$Manifest)
    if (!$env:ImageVersion) { return }
    $tree = git --no-replace-objects show -s --format='%T %P' HEAD
    if ($LASTEXITCODE -or $tree -cnotmatch '^[0-9a-f]{40} ([0-9a-f]{40}) ([0-9a-f]{40})$') { return }
    $hash = (Get-FileHash -LiteralPath $Manifest).Hash
    $bytes = [Text.Encoding]::UTF8.GetBytes("$tree $hash $env:ImageOS $env:ImageVersion")
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
}

function Find-PassedChecks {
    param([string]$Stamp, [string]$Head)
    if ($Stamp -cnotmatch '^[0-9A-F]{64}$' -or $Head -cnotmatch '^[0-9a-f]{40}$') { return }
    $api = 'https://api.github.com/repos/Cyrainbow/YumeCream/actions'
    $headers = @{ Authorization = "Bearer $env:GH_TOKEN" }
    try {
        $query = "event=pull_request&head_sha=$Head&per_page=1"
        $list = Invoke-RestMethod "$api/workflows/windows.yml/runs?$query" -Headers $headers -TimeoutSec 8
        if (!$list.workflow_runs) { return }
        $run = $list.workflow_runs[0]
        if ($run.event -cne 'pull_request' -or $run.conclusion -cne 'success' -or
            $run.head_repository.full_name -cne 'Cyrainbow/YumeCream' -or $run.head_sha -cne $Head -or
            $run.path -cne '.github/workflows/windows.yml' -or $run.id -notmatch '^[0-9]+$' -or
            !$run.run_started_at -or [datetimeoffset]$run.run_started_at -lt [datetimeoffset]::UtcNow.AddHours(-24)) { return }
        $jobs = Invoke-RestMethod "$api/runs/$($run.id)/jobs" -Headers $headers -TimeoutSec 8
        foreach ($job in $jobs.jobs) {
            if ($job.name -cne 'Windows build, offline tests and source integrity' -or $job.conclusion -cne 'success') { continue }
            foreach ($step in $job.steps) {
                if ($step.name -ceq "Application and playback checks $Stamp" -and $step.conclusion -ceq 'success') {
                    return $run.id
                }
            }
        }
    } catch { Write-Warning 'No verifiable PR result. Running the application and playback suites.' }
}
