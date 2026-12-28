#requires -Version 7.0
# CI only. The release scripts and local developer builds never fetch a binary.
function Find-VerifiedCore {
    param([string]$Prefix)
    # A PR cache can shadow a main cache. Get the expected archive hash from
    # main's namespace, never from the restored files or the restore action.
    $api = 'https://api.github.com/repos/Cyrainbow/YumeCream/actions'
    $headers = @{ Authorization = "Bearer $env:GH_TOKEN" }
    try {
        $query = "ref=refs%2Fheads%2Fmain&key=$Prefix&sort=created_at&direction=desc&per_page=5"
        $list = Invoke-RestMethod "$api/caches?$query" -Headers $headers -TimeoutSec 8
        foreach ($entry in $list.actions_caches) {
            if ($entry.ref -cne 'refs/heads/main' -or
                $entry.key -cnotmatch "^$Prefix([a-f0-9]{64})-([0-9]+)-([0-9]+)$") { continue }
            $id = $Matches[2]
            $attempt = $Matches[3]
            $run = Invoke-RestMethod "$api/runs/$id/attempts/$attempt" -Headers $headers -TimeoutSec 8
            if ($run.repository.full_name -ceq 'Cyrainbow/YumeCream' -and
                $run.path -ceq '.github/workflows/windows.yml' -and $run.head_branch -ceq 'main' -and
                $run.event -cin 'push','workflow_dispatch','schedule' -and $run.conclusion -ceq 'success') {
                return $entry.key
            }
        }
    } catch { Write-Warning 'Cannot establish the origin of the native cache. Building from source.' }
}

function Import-VerifiedCore {
    param([string]$Archive, [string]$Digest, [string]$Destination)
    if (Test-Path -LiteralPath $Destination) { throw 'Expected a clean build directory.' }
    try {
        if ($Digest -cnotmatch '^[a-f0-9]{64}$' -or (Get-FileHash -LiteralPath $Archive).Hash -ne $Digest) {
            throw 'Archive hash mismatch.'
        }
        $stage = Join-Path (Split-Path -Parent $Archive) ([guid]::NewGuid().ToString('N'))
        [IO.Compression.ZipFile]::ExtractToDirectory($Archive, $stage)
        . "$PSScriptRoot/native/Payload.ps1"
        $null = Get-YumeCreamCorePayload -CoreDir $stage
    } catch {
        Write-Warning 'Invalid or incomplete native cache. Building from source.'
        return $false
    }
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $Destination))
    [IO.Directory]::Move($stage, $Destination)
    return $true
}

function Export-VerifiedCore {
    param([string]$Directory, [string]$Archive)
    . "$PSScriptRoot/native/Payload.ps1"
    $null = Get-YumeCreamCorePayload -CoreDir $Directory
    # Let actions/cache compress the archive once. Never cache the checkout,
    # NuGet directory, build environment or native source downloads.
    [IO.Compression.ZipFile]::CreateFromDirectory($Directory, $Archive,
        [IO.Compression.CompressionLevel]::NoCompression, $false)
    return (Get-FileHash -LiteralPath $Archive).Hash.ToLowerInvariant()
}
