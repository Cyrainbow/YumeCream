# The release and the test client must consume exactly the same native files.
# Keys are package-relative paths, never paths supplied by a downloaded manifest.
function Get-YumeCreamCorePayload {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$CoreDir)
    $corePath = (Get-Item -LiteralPath $CoreDir).FullName
    $pins = Get-Content -Raw -LiteralPath "$PSScriptRoot/payload.json" | ConvertFrom-Json -AsHashtable
    $lock = Get-Content -Raw -LiteralPath "$PSScriptRoot/lock.json" | ConvertFrom-Json -AsHashtable
    $manifest = Join-Path $corePath 'manifest.json'
    $text = Get-Content -Raw -LiteralPath $manifest -Encoding utf8
    $meta = $text | ConvertFrom-Json -AsHashtable
    if ($text -match '(?i)[a-z]:[\\/]+(?:users|documents and settings)[\\/]' -or
        $text -match '(?i)https?://[^/\s"]+@|gh[pousr]_[a-z0-9]{30,}|github_pat_') {
        throw 'Unexpected private data in the native manifest'
    }
    foreach ($name in $lock.sources.Keys) {
        if ($meta.sources[$name].sha256 -ne $lock.sources[$name].sha256 -or
            $meta.sources[$name].url -cne $lock.sources[$name].url) { throw "Native source mismatch: $name" }
    }
    foreach ($required in '--enable-gpl','--enable-version3','--enable-d3d11va','--enable-libdav1d','--disable-network') {
        if (!$meta.ffmpeg.Contains($required)) { throw "Missing FFmpeg option: $required" }
    }
    if ($meta.ffmpeg -match '--enable-(nonfree|libdvd|libx26|openssl)' -or
        $meta.files['libmpv-2.dll'] -eq '0CDEA144D82472C0FA7B74E6184D30CBEA123D2BCAD9F4F8DEC9BDED4FCCB62A') {
        throw 'Refusing a legacy or unsupported playback core.'
    }
    $names = @($pins.compiled) + @($pins.runtime.Keys)
    if ($meta.files.Count -ne $names.Count) { throw 'Unexpected native DLL count' }
    $payload = @{}
    $allowed = @{}
    function Add-CoreFile([string]$relative, [string]$target, [string]$digest) {
        $src = Join-Path $corePath $relative
        if ($digest -notmatch '^[0-9a-f]{64}$' -or
            (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash -ne $digest) {
            throw "Core file mismatch: $relative"
        }
        $allowed[$relative] = $true
        $payload[$target] = @{Path=$src; Hash=$digest}
    }
    foreach ($name in $names) {
        $digest = $meta.files[$name]
        if ($pins.runtime.Contains($name) -and $digest -ne $pins.runtime[$name]) { throw "Wrong runtime: $name" }
        Add-CoreFile "bin/$name" $name $digest
    }
    # The former monolithic DLL has no import references to our shared FFmpeg build.
    $mpv = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($payload['libmpv-2.dll'].Path))
    foreach ($name in $pins.compiled) {
        if ($name -ne 'libmpv-2.dll' -and (!$mpv.Contains($name) -or $name -notin $meta.dependencies['libmpv-2.dll'])) {
            throw "libmpv does not reference the expected shared library: $name"
        }
    }
    foreach ($notice in $pins.notices.Keys) {
        Add-CoreFile "licenses/$notice" ("licenses/native/$notice".Replace('/','\')) $pins.notices[$notice]
    }
    Add-CoreFile 'manifest.json' 'licenses\native-manifest.json' (Get-FileHash -LiteralPath $manifest).Hash
    foreach ($item in Get-ChildItem -LiteralPath $corePath -Recurse -Force) {
        $rel = [IO.Path]::GetRelativePath($corePath,$item.FullName).Replace('\','/')
        if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or (!$item.PSIsContainer -and !$allowed.ContainsKey($rel))) {
            throw "Unexpected core file or link: $rel"
        }
    }
    return $payload
}

function Copy-YumeCreamCorePayload {
    param([Parameter(Mandatory)][hashtable]$Payload,[Parameter(Mandatory)][string]$Destination)
    foreach ($key in $Payload.Keys) {
        $target = Join-Path $Destination $key
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        if (![IO.File]::Exists($target)) { [IO.File]::Copy($Payload[$key].Path, $target, $false) }
        if ((Get-FileHash -LiteralPath $target).Hash -ne $Payload[$key].Hash) { throw "Native copy mismatch: $key" }
    }
}
