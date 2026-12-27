# Only the release font resources should be present in isolated WPF checks.
# No downloaded MiSans files or personal font caches enter the test application.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Root,[Parameter(Mandatory)][string]$Work)
$ErrorActionPreference='Stop'
$target=[IO.Directory]::CreateDirectory((Join-Path $Work 'src/Fonts')).FullName
foreach($name in 'LocalMiSans.cs','UiFonts.props','SourceHanSansCN-Regular.otf',
                 'SourceHanSansCN-Medium.otf','SourceHanSansCN-Bold.otf'){
    $file=Get-Item -LiteralPath (Join-Path $Root "src/Fonts/$name")
    if($file.PSIsContainer -or $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){
        throw "Invalid test input: $name"
    }
    Copy-Item -LiteralPath $file.FullName -Destination $target
}
