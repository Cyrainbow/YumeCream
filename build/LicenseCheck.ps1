#requires -Version 7.0
# Notice hashes are taken from the reviewed distribution. Changing the dependency
# list or the included text requires another review, even if a DLL name is unchanged.
[CmdletBinding()]
param([string]$PublishDir, [switch]$Lean)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$notices = @{
    'LICENSE' = '3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986'
    'licenses/Apache-2.0.txt' = 'cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30'
    'licenses/dotnet-MIT.txt' = 'd7a68596ab69b06f51ca278a6545148e4269a9381c26d597c13df5d88e08cf5b'
    'licenses/dotnet-NOTICES.txt' = '30223b42688d7bd349b4dcf0008ee14b4f2364a6a7fc504ee2e4276f873c7e20'
    'licenses/efcore-MIT.txt' = 'ae48df11a335dc1a615f4f938b69cba73bcf4485c4f97af49b38efb0f216353b'
    'licenses/FFmpeg-LICENSE.txt' = 'e6dc72d5665a1ebd6dcc841de59278dad4ca77ecc47b03f1064a55c3e9ea8bb8'
    'licenses/harfbuzz-ms-use.txt' = 'c2cfccb812fe482101a8f04597dfc5a9991a6b2748266c47ac91b6a5aae15383'
    'licenses/LGPL-2.1.txt' = '246041b6ecf9bc32d718a62c57877c78b5eb397b6467e74ed7ae2626ab189c30'
    'licenses/MiSans-Agreement.pdf' = '4a93a27cd2bd81b3b5ecfd0a853144a876fa26938a93a68443c67d74172fcb86'
    'licenses/mpv-Copyright.txt' = 'bfe9ee4cceabcb8ecbfadf208d04156f73d801e6a57369a5606bb8341e204a23'
    'licenses/mpv-GPL.txt' = 'edaef632cbb643e4e7a221717a6c441a4c1a7c918e6e4d56debc3d8739b233f6'
    'licenses/nsis-COPYING.txt' = '388357c1215ff403c5ebde3a5ecd273e68f8b79a579996775245d1ee65442aba'
    'licenses/pcre2-sljit.txt' = '5f216505c0f6ea3273caec89e766eef93cdeb7bbb0c429f9360116d7c938feeb'
    'licenses/rust-core-arch-MIT.txt' = '29662666b44dff84977b46e05642cdef910bc3a93a17b5fd86e632bafa59cf21'
    'licenses/rust-core-simd-MIT.txt' = 'eb07d497d26e6d68fbc76e793f5e5c9cfa197df2a580e47383569c287a55edf9'
    'licenses/rust-libm.txt' = '3823dda7cf046602f4b4e77ec8e227863dc4736037cc85bb33d9f19febe16bb7'
    'licenses/SQLitePCLRaw-NOTICE.txt' = '485b276b3d2bfaa26df348e1e5c84df3648981e09b88531a6a53006f0705c24b'
    'licenses/windowsdesktop-MIT.txt' = 'a89886665765362eb77e0f8e26602c924520041d1711b2eedc136434fe4d01ab'
}
foreach ($name in $notices.Keys) {
    $expected = $notices[$name]
    if ((Get-FileHash -LiteralPath (Join-Path $root $name)).Hash -ne $expected) {
        throw "Source notice changed: $name"
    }
    if ($PublishDir -and !($Lean -and $name -eq 'licenses/MiSans-Agreement.pdf')) {
        if ((Get-FileHash -LiteralPath (Join-Path $PublishDir $name)).Hash -ne $expected) {
            throw "Distribution notice changed: $name"
        }
    }
}
if ($PublishDir) {
    $deps = Get-Content -Raw -LiteralPath (Join-Path $PublishDir 'YumeCream.deps.json') | ConvertFrom-Json -AsHashtable
    $components = @(
        'Microsoft.Data.Sqlite/10.0.16','Microsoft.Data.Sqlite.Core/10.0.16',
        'SQLitePCLRaw.bundle_e_sqlite3/2.1.14','SQLitePCLRaw.core/2.1.14',
        'SQLitePCLRaw.lib.e_sqlite3/2.1.14','SQLitePCLRaw.provider.e_sqlite3/2.1.14'
    )
    if (!$Lean) {
        $components += 'runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.16',
                       'runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64/10.0.16'
    }
    $versions = @($deps.libraries.Keys | Where-Object { $_ -notlike 'YumeCream/*' })
    if (Compare-Object -ReferenceObject $components -DifferenceObject $versions) {
        throw 'Dependency inventory changed. Review the exact package versions and third-party notices.'
    }
}
Write-Host "Verified $($notices.Count) project and third-party notice files."
