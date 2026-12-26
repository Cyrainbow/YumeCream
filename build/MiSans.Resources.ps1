# MiSans 4.009. Use the same pins when obtaining the fonts and checking the final WPF resources.
function Get-YumeCreamMiSansHashes {
    [ordered]@{
        'MiSans-Regular.ttf'='9C120F0A849BC0AA5048DAAE2A3C0F6EECD828B5B33FCE682A9622833F5FEEA6'
        'MiSans-Demibold.ttf'='209BC982DDA59DC05F6DDA1C6145B91DEA8FD24A28F903FE7F009313B06DC8E3'
        'MiSans-Semibold.ttf'='77C23F31AE124867778344970155A0C8D34A89897DEDAAB81AEEE82FF00A4CE6'
    }
}

function Assert-YumeCreamFontResources {
    param([Parameter(Mandatory)][string] $Directory, [Parameter(Mandatory)][bool] $Embedded)
    $expected = @{}
    if ($Embedded) {
        $pdf = Join-Path $Directory 'licenses/MiSans-Agreement.pdf'
        if ((Get-FileHash -LiteralPath $pdf -Algorithm SHA256).Hash -ne '4A93A27CD2BD81B3B5ECFD0A853144A876FA26938A93A68443C67D74172FCB86') {
            throw 'Unexpected MiSans agreement'
        }
        foreach ($entry in (Get-YumeCreamMiSansHashes).GetEnumerator()) {
            $expected['fonts/' + $entry.Key] = $entry.Value
        }
    }

    # Read only packaged data. Do not load the application or deserialize arbitrary objects.
    $file = [IO.File]::OpenRead((Join-Path $Directory 'YumeCream.dll'))
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($file)
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $section = $pe.GetSectionData($pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress)
        $found = $false
        foreach ($handle in $metadata.ManifestResources) {
            $resource = $metadata.GetManifestResource($handle)
            if ($metadata.GetString($resource.Name) -ne 'YumeCream.g.resources') { continue }
            if ($found -or !$resource.Implementation.IsNil) { throw 'Unexpected WPF resource container' }
            $found = $true
            $blob = $section.GetReader()
            $blob.Offset = $resource.Offset
            $length = $blob.ReadInt32()
            $stream = [IO.MemoryStream]::new($blob.ReadBytes($length), $false)
            $reader = [Resources.ResourceReader]::new($stream)
            try {
                $items = $reader.GetEnumerator()
                while ($items.MoveNext()) {
                    $key = $items.Key
                    if ($key -notmatch '\.(ttf|otf|ttc|woff2?)$') { continue }
                    if (!$expected.ContainsKey($key)) { throw "Unexpected embedded font: $key" }
                    [string]$type = ''
                    [byte[]]$data = $null
                    $reader.GetResourceData($key, [ref]$type, [ref]$data)
                    # WPF stores a stream as a 32-bit byte count followed by the original TTF.
                    if ($type -ne 'ResourceTypeCode.Stream' -or [BitConverter]::ToInt32($data, 0) -ne ($data.Length - 4)) {
                        throw "Invalid embedded font stream: $key"
                    }
                    $font = [IO.MemoryStream]::new($data, 4, $data.Length - 4, $false)
                    try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($font)) }
                    finally { $font.Dispose() }
                    if ($hash -ne $expected[$key]) { throw "Embedded MiSans hash mismatch: $key" }
                    $expected.Remove($key)
                }
            } finally { $reader.Dispose(); $stream.Dispose() }
        }
        if (!$found) { throw 'Missing WPF resources' }
        if ($expected.Count) { throw "Missing embedded fonts: $($expected.Keys -join ', ')" }
    } finally {
        if ($pe) { $pe.Dispose() }
        $file.Dispose()
    }
}
