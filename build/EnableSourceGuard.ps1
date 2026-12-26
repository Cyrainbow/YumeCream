#requires -Version 7.0
# Install outside the working tree so that changing branches cannot remove the guard.
$ErrorActionPreference='Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $path=git rev-parse --absolute-git-dir
    if ($LASTEXITCODE -or !$path) { throw 'Expected a Git checkout.' }
    $destination=Join-Path $path 'YumeCream-hooks'
    $current=git config --get core.hooksPath
    if ($current) { $current=$current.Replace('\','/') }
    if ($current -and $current -ne 'build/hooks' -and $current -ne $destination.Replace('\','/')) {
        throw 'Existing hooksPath found. Integrate the guard with the existing hooks manually.'
    }
    if (!$current -and (Get-ChildItem "$path/hooks" -File -ErrorAction SilentlyContinue | Where-Object Name -NotLike '*.sample')) {
        throw 'Custom Git hooks found. Refusing to disable them.'
    }
    python -B build/SourceGuard.py
    if ($LASTEXITCODE) { throw 'Unverified source history.' }
    if ((Test-Path $destination) -and (Get-Item $destination -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'A regular hooks directory is required.'
    }
    [void][IO.Directory]::CreateDirectory($destination)
    foreach ($src in 'build/SourceGuard.py','build/hooks/pre-push') {
        $file=Join-Path $destination (Split-Path $src -Leaf)
        if ((Test-Path -LiteralPath $file) -and (Get-Item -LiteralPath $file -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw 'Unexpected link in hooks directory.'
        }
        [IO.File]::Copy((Resolve-Path -LiteralPath $src).Path,$file,$true)
    }
    if (!$IsWindows) { chmod +x "$destination/pre-push"; if ($LASTEXITCODE) { throw 'Hook permission failed.' } }
    git config --local core.hooksPath ($destination.Replace('\','/'))
    if ($LASTEXITCODE) { throw 'Cannot activate source guard.' }
    Write-Host 'YumeCream source guard installed for this checkout only.'
} finally { Pop-Location }
