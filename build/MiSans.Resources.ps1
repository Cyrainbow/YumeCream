# Validate the actual resource bytes as well as the build inputs. MiSans is
# optional user data and is never a permitted resource in the application.
function Get-SourceHanSansPins {
    return [ordered]@{
        'SourceHanSansCN-Regular.otf'='E2BC8A2E7F37474B774FFF8DB758681ECE40BB6947A90D571BCE9DD60671A8E4'
        'SourceHanSansCN-Medium.otf'='A94E558A2FE972BEE4F46BCE0843ABFF37063FD68C33F1E7D9058F6F09432B01'
        'SourceHanSansCN-Bold.otf'='62383707C086A32F3AFD5E293F34C7EFF64C7FEA31F579FDC6CBE34D920519A6'
    }
}

function Assert-YumeCreamFontResources {
    param([Parameter(Mandatory)][string] $Directory, [Parameter(Mandatory)][bool] $Embedded, [switch]$Mini)
    if ($Embedded) { throw 'MiSans must not be embedded in the release.' }
    $assembly = if ($Mini) { 'YumeCream.Mini' } else { 'YumeCream' }
    $expected=@{
        'art/yumecream.ico'='361BB66E152A7873A02E88F8CA681530EF0D3A26CCD39CE18A5DBF580BED3A57'
    }
    if ($Mini) {
        $expected.Add('minioverlay.baml',$null)
        $expected.Add('fonts/sourcehansanscn-regular.otf',(Get-SourceHanSansPins)['SourceHanSansCN-Regular.otf'])
    } else {
        $expected.Add('app.baml',$null)
        $expected.Add('playback/playbackoverlay.baml',$null)
        foreach ($pin in (Get-SourceHanSansPins).GetEnumerator()) {
            $expected.Add("fonts/$($pin.Key.ToLowerInvariant())",$pin.Value)
        }
    }
    # Read only packaged data. Do not load the application or deserialize arbitrary objects.
    $file = [IO.File]::OpenRead((Join-Path $Directory "$assembly.dll"))
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($file)
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $section = $pe.GetSectionData($pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress)
        $found = $false
        foreach ($handle in $metadata.ManifestResources) {
            $resource = $metadata.GetManifestResource($handle)
            if ($metadata.GetString($resource.Name) -cne "$assembly.g.resources") { continue }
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
                    if (!$expected.ContainsKey($key) -or $key -cne $key.ToLowerInvariant()) {
                        throw "Unexpected or duplicate embedded resource: $key"
                    }
                    [string]$type=''
                    [byte[]]$bytes=$null
                    $reader.GetResourceData($key,[ref]$type,[ref]$bytes)
                    if ($type -cne 'ResourceTypeCode.Stream' -or $bytes.Length -le 4 -or
                        [BitConverter]::ToInt32($bytes,0) -ne $bytes.Length-4) {throw "Invalid WPF stream: $key"}
                    if ($expected[$key]) {
                        $content=[IO.MemoryStream]::new($bytes,4,$bytes.Length-4,$false)
                        try {
                            if ((Get-FileHash -InputStream $content).Hash -ne $expected[$key]) {throw "Unapproved WPF resource: $key"}
                        } finally { $content.Dispose() }
                    }
                    $expected.Remove($key)
                }
            } finally { $reader.Dispose(); $stream.Dispose() }
        }
        if (!$found -or $expected.Count) { throw "Missing WPF resources: $($expected.Keys -join ', ')" }
        if ($Mini) { Write-Host 'Verified the independent mini player overlay, icon and Source Han Sans CN Regular.' }
        else { Write-Host 'Verified the three embedded Source Han Sans CN faces, icon and WPF resource inventory.' }
    } finally {
        if ($pe) { $pe.Dispose() }
        $file.Dispose()
    }
}
