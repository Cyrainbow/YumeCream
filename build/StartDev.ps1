#requires -Version 7.0
# Build a portable development copy. Never install the app or use its installed profile.
[CmdletBinding()]
param([switch]$NoLaunch, [switch]$Offline, [switch]$InstallGuard)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root '.work/dev'
$app = Join-Path $work 'app'
$core = Join-Path $root 'artifacts/local-core'
$packages = Join-Path $root '.work/packages'
$dotnet = Join-Path $root '.tools/dotnet/dotnet.exe'

function Set-DevEnvironment([string]$Name, [string]$Value) {
    if (!$saved.ContainsKey($Name)) { $saved[$Name] = [Environment]::GetEnvironmentVariable($Name) }
    [Environment]::SetEnvironmentVariable($Name, $Value)
}

function Assert-DevPaths {
    foreach ($path in '.work', $work, "$work/build", "$work/python", "$work/wheels", "$work/native-tools.txt",
             $app, "$app/Data", "$app/verification-local", "$app/portable.flag", 'artifacts', $core, $packages) {
        if ((Test-Path -LiteralPath $path) -and
            (Get-Item -Force -LiteralPath $path).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw 'The development profile, output and cache directories must not be links.'
        }
    }
}

$saved = @{}
Push-Location -LiteralPath $root
try {
    if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
        throw 'Use PowerShell 7 x64 on Windows x64.'
    }
    Get-Command git.exe, python.exe, curl.exe -CommandType Application | Out-Null
    if (!(Test-Path -LiteralPath $dotnet)) {
        $dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
    }
    $py = & python.exe -I -B -c "import sys; print(sys.version_info[:2] == (3, 12) and sys.maxsize > 2**32)"
    if ($LASTEXITCODE -or $py -ne 'True') { throw 'Put Python 3.12 x64 with pip on PATH as python.exe.' }
    Assert-DevPaths
    Set-DevEnvironment DOTNET_CLI_HOME $work
    Set-DevEnvironment DOTNET_ROOT (Split-Path -Parent $dotnet)
    Set-DevEnvironment DOTNET_ROOT_X64 $env:DOTNET_ROOT
    Set-DevEnvironment DOTNET_NOLOGO '1'
    Set-DevEnvironment DOTNET_GENERATE_ASPNET_CERTIFICATE 'false'
    Set-DevEnvironment DOTNET_CLI_TELEMETRY_OPTOUT '1'
    Set-DevEnvironment DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE '1'
    Set-DevEnvironment NUGET_PACKAGES $packages
    Set-DevEnvironment PYTHONUTF8 '1'
    $sdk = & $dotnet --version
    if ($LASTEXITCODE -or $sdk -notmatch '^10\.0\.\d+$') { throw 'Select the .NET 10 x64 SDK (CI uses 10.0.405).' }
    $runtimes = & $dotnet --list-runtimes
    if ($LASTEXITCODE -or !($runtimes -match '^Microsoft.WindowsDesktop.App 10\.')) { throw '.NET 10 Desktop Runtime x64 required.' }

    Write-Host '[1/4] Checking source history, licenses and artwork'
    if ($InstallGuard) { & "$PSScriptRoot/EnableSourceGuard.ps1" }
    else {
        & python.exe -I -B build/SourceGuard.py
        if ($LASTEXITCODE) { throw 'Use a full clone of YumeCream with its original history.' }
    }
    & "$PSScriptRoot/LicenseCheck.ps1"
    & "$PSScriptRoot/PrepareFonts.ps1" -Offline:$Offline

    Write-Host '[2/4] Preparing the verified playback core (the first build takes longer)'
    if (!(Test-Path -LiteralPath $core)) {
        # Install only the two pinned native build dependencies, never the CI video generator.
        $pins = @(Get-Content -LiteralPath "$PSScriptRoot/native/ci-requirements.txt" |
            Where-Object { $_ -match '^(pefile|zstandard)==[\d.]+ --hash=sha256:[a-f0-9]{64}$' })
        if ($pins.Count -ne 2) { throw 'Expected two pinned native build tools.' }
        [void][IO.Directory]::CreateDirectory($work)
        $requirements = Join-Path $work 'native-tools.txt'
        $pins | Set-Content -LiteralPath $requirements -Encoding ascii
        $tools = Join-Path $work 'python'
        $wheels = Join-Path $work 'wheels'
        $pip = @('--no-deps', '--only-binary=:all:', '--require-hashes', '--no-cache-dir',
            '--disable-pip-version-check', '--no-input', '-r', $requirements)
        if (!$Offline) {
            & python.exe -I -B -m pip --isolated download --dest $wheels @pip
            if ($LASTEXITCODE) { throw 'Could not fetch the pinned native build dependencies.' }
        }
        # Re-check cached wheels offline too, before importing any build tools.
        & python.exe -I -B -m pip --isolated install --no-index --find-links $wheels --target $tools --upgrade @pip
        if ($LASTEXITCODE) { throw 'Could not verify and install build tools. Run once online before using -Offline.' }
        Set-DevEnvironment PYTHONPATH $tools
        Set-DevEnvironment PYTHONNOUSERSITE '1'
    }
    & "$PSScriptRoot/get-mpv.ps1" -Offline:$Offline

    Write-Host '[3/4] Restoring locked packages and compiling YumeCream'
    $project = 'src/AnimeDesk.csproj'
    # portable.flag isolates the library. Verification also redirects optional
    # user fonts, which otherwise share the installed Windows profile.
    $output = @('--artifacts-path', "$work/build", '-p:Verification=true')
    $source = @('--source', 'https://api.nuget.org/v3/index.json')
    if ($Offline) { $source = @('--source', $packages, '-p:NuGetAudit=false') }
    & $dotnet restore $project --locked-mode @output @source
    if ($LASTEXITCODE) { throw 'Restore failed. Check package availability and the dependency lock.' }
    & $dotnet build $project -c Release --no-restore @output -o $app
    if ($LASTEXITCODE) { throw 'Build failed. Close the development copy before rebuilding.' }

    Write-Host '[4/4] Checking the isolated development copy'
    Assert-DevPaths
    . "$PSScriptRoot/MiSans.Resources.ps1"
    Assert-YumeCreamFontResources -Directory $app -Embedded $false
    Assert-YumeCreamFontResources -Directory $app -Embedded $false -Mini
    foreach ($name in 'YumeCream.Mini.exe','YumeCream.Mini.deps.json','YumeCream.Mini.runtimeconfig.json') {
        if (![IO.File]::Exists((Join-Path $app $name))) { throw "Missing development component: $name" }
    }
    & python.exe -I -B build/SourceGuard.py --database-dir $app
    if ($LASTEXITCODE) { throw 'Unexpected database components.' }
    $manifest = Get-Content -LiteralPath "$core/manifest.json" -Raw | ConvertFrom-Json -AsHashtable
    foreach ($file in $manifest.files.GetEnumerator()) {
        if ((Get-FileHash -LiteralPath (Join-Path $app $file.Key)).Hash -ne $file.Value) {
            throw "Playback component mismatch: $($file.Key)"
        }
    }
    $flag = Join-Path $app 'portable.flag'
    if (![IO.File]::Exists($flag)) { [IO.File]::Open($flag, [IO.FileMode]::CreateNew).Dispose() }
    $exe = Join-Path $app 'YumeCream.exe'
    if (![IO.File]::Exists($exe) -or ![IO.File]::Exists($flag)) { throw 'The portable development copy is incomplete.' }
    Write-Host 'Development only: .work/dev/app/YumeCream.exe (Data and verification-local stay beside the app)'
    if (!$NoLaunch) { Start-Process -FilePath $exe -WorkingDirectory $app -ArgumentList '--quiet-left' }
} finally {
    foreach ($name in $saved.Keys) {
        if ($null -eq $saved[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    }
    Pop-Location
}
