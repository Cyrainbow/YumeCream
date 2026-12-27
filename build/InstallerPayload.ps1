#requires -Version 7.0
function Assert-YumeCreamCandidateDirectory([string]$Directory,[string]$Version) {
    $absolute = [IO.Path]::GetFullPath($Directory,$PWD.Path)
    $leaf = [IO.Path]::GetFileName([IO.Path]::TrimEndingDirectorySeparator($absolute))
    if ($leaf -match '^(?:YumeCream-)?(?:Private|Public|Personal|Lean)(?:-|$)' -or
        ($leaf -match '^(?:YumeCream|Release|Candidate)-v?(\d+\.\d+\.\d+)(?:-|$)' -and $Matches[1] -cne $Version)) {
        throw "Do not use a legacy edition or another version's directory for $Version."
    }
    for ($path = $absolute; $path; $path = [IO.Path]::GetDirectoryName($path)) {
        if (!(Test-Path -LiteralPath $path)) { continue }
        $folder = Get-Item -LiteralPath $path -Force
        if (!$folder.PSIsContainer -or $folder.PSProvider.Name -ne 'FileSystem' -or
            $folder.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "A packaging destination must be a regular directory: $path"
        }
    }
}

# Read only. Never launch the installer or load its libraries.
# The caller must already have checked every portable path against the product allowlist.
function Assert-YumeCreamInstaller {
    param([Parameter(Mandatory)][string]$Installer,
          [Parameter(Mandatory)][string]$Portable,
          [Parameter(Mandatory)][string]$Version)
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Installer)
    if ($info.ProductName -cne 'YumeCream' -or $info.ProductVersion -cne $Version) {
        throw 'Installer version mismatch.'
    }
    $expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    # NSIS 3.13 Unicode plugins and the wizard bitmap rendered from the approved A4 artwork.
    $expected.Add('$PLUGINSDIR\nsDialogs.dll','9C76F4D53CEEE2A471C936E0899688405E1009CE962D140E9ACB49ED68D114CB')
    $expected.Add('$PLUGINSDIR\System.dll','AFE032F942E2ED0BF7494EC08BA813F5739FB522C640BDE81D30ECAF9F894432')
    $expected.Add('$PLUGINSDIR\modern-wizard.bmp','E4627C82FE7426B5190971504BE412B277E907BADA9FDD7385E7882BDFC74B6A')
    $zip = [IO.Compression.ZipFile]::OpenRead($Portable)
    try {
        foreach ($entry in $zip.Entries) {
            if ($entry.FullName -ceq 'YumeCream/portable.flag') { continue }
            if ($entry.FullName -cnotmatch '^YumeCream/[^\\:]+$' -or $entry.FullName -match '/(\.{1,2}|)(/|$)') {
                throw "Unexpected portable path: $($entry.FullName)"
            }
            $key = '$R1\' + $entry.FullName.Substring('YumeCream/'.Length).Replace('/','\')
            $stream = $entry.Open()
            try { $expected.Add($key,(Get-FileHash -InputStream $stream).Hash) }
            finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }

    $listing = & 7z.exe l -slt -tNsis $Installer
    if ($LASTEXITCODE) { throw 'Failed to inspect the NSIS installer.' }
    if ("Physical Size = $((Get-Item -LiteralPath $Installer).Length)" -cnotin $listing) {
        throw 'Unexpected extra content outside the installer.'
    }
    $remaining = [Collections.Generic.HashSet[string]]::new($expected.Keys,[StringComparer]::Ordinal)
    $entries = $false
    $uninstaller = '$R1\Uninstall.exe'
    $seenUninstaller = $false
    foreach ($line in $listing) {
        if ($line -ceq '----------') { $entries = $true; continue }
        if (!$entries -or !$line.StartsWith('Path = ')) { continue }
        $name = $line.Substring(7)
        # Some 7-Zip versions reconstruct WriteUninstaller's output.
        if ($name -ceq $uninstaller -and !$seenUninstaller) { $seenUninstaller = $true; continue }
        if (!$remaining.Remove($name)) { throw "Unexpected NSIS entry: $name" }
    }
    if ($remaining.Count) { throw "Missing NSIS entries: $($remaining -join ', ')" }

    $base = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    $leaf = 'YumeCream-installer-' + [guid]::NewGuid().ToString('N')
    $dest = Join-Path $base $leaf
    $null = New-Item -ItemType Directory -Path $dest
    try {
        & 7z.exe x -tNsis -bd -y "-o$dest" $Installer | Out-Null
        if ($LASTEXITCODE) { throw 'Failed to unpack the NSIS installer.' }
        foreach ($item in Get-ChildItem -LiteralPath $dest -Recurse -Force) {
            $relative = [IO.Path]::GetRelativePath($dest,$item.FullName)
            if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Link in installer.' }
            if ($item.PSIsContainer) { continue }
            if ($seenUninstaller -and $relative -ceq $uninstaller -and $item.Length) { continue }
            if (!$expected.ContainsKey($relative) -or
                (Get-FileHash -LiteralPath $item.FullName).Hash -cne $expected[$relative]) {
                throw "Installer bytes differ from the portable package or approved NSIS assets: $relative"
            }
            [void]$expected.Remove($relative)
        }
        if ($expected.Count) { throw "Missing extracted NSIS files: $($expected.Keys -join ', ')" }
    } finally {
        $folder = Get-Item -LiteralPath $dest -Force
        if ($folder.FullName -ceq (Join-Path $base $leaf) -and $leaf -cmatch '^YumeCream-installer-[a-f0-9]{32}$' -and
            !$folder.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $folder.FullName -Recurse -Force
        }
    }
    Write-Host 'Verified installer and portable file equality, installer plugins and artwork.'
}
