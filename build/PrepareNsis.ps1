#requires -Version 7.0
# Extract a pinned NSIS into this checkout only. No machine-wide installer.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$archive = Join-Path $root '.work/packaging/nsis-3.13.zip'
$target = Join-Path $root '.tools/nsis'
$sha = 'BA63DFFC4410EE89193E1CB5A41989991BD77C61068DA17E3156D136B7B0B3D8'
if (Test-Path "$target/nsis-3.13") { throw 'An NSIS toolchain already exists. Use a fresh checkout.' }
[void][IO.Directory]::CreateDirectory((Split-Path $archive -Parent))
foreach ($mirror in 'downloads','netix','pilotfiber','phoenixnap','versaweb') {
    $hostName = if ($mirror -eq 'downloads') { 'downloads.sourceforge.net' } else { "$mirror.dl.sourceforge.net" }
    $uri = "https://$hostName/project/nsis/NSIS%203/3.13/nsis-3.13.zip"
    & curl.exe --disable --proto '=https' --proto-redir '=https' --max-redirs 4 --max-filesize 20000000 `
        --fail --silent --show-error --location --max-time 60 --output $archive $uri
    if (!$LASTEXITCODE -and (Get-FileHash -LiteralPath $archive).Hash -eq $sha) {
        Expand-Archive -LiteralPath $archive -DestinationPath $target
        if (!(Test-Path "$target/nsis-3.13/Bin/makensis.exe")) { throw 'Unexpected NSIS layout' }
        return
    }
}
throw 'Unable to obtain verified NSIS 3.13.'
