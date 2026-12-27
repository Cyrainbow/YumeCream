# YumeCream · Windows x64 数据库源码核验

YumeCream 的 Windows x64 安装包和便携包使用同一组数据库组件。六份 NuGet 包提供五个 DLL。Microsoft.Data.Sqlite 10.0.16 本身是依赖入口，实际程序集来自 Microsoft.Data.Sqlite.Core。以下为原始文件 SHA-256。归档中的 `sources.json` 另列 NuGet 下载地址、整包 SHA-256、包内路径、源码地址及散列。

| DLL | 包版本 | SHA-256 |
| --- | --- | --- |
| Microsoft.Data.Sqlite.dll | 10.0.16 | `c15fa4fed97d04389bc05b113666f3750034e5c56a2e7cf2baac6a89d0b9fc24` |
| SQLitePCLRaw.batteries_v2.dll | 2.1.14 | `29c9cf3060789066682ba5fbf81dea584563e6ab60b5d9861c73ba8b29ed1142` |
| SQLitePCLRaw.core.dll | 2.1.14 | `e60e22452ba79c306a59ecc01a97c29bafe69d9fa612f40253852ed450ad27e8` |
| SQLitePCLRaw.provider.e_sqlite3.dll | 2.1.14 | `04d57c32e7f780a9040776b8b0dc6ba59d42dfcc9363521ac4fd6b800b6de500` |
| e_sqlite3.dll | 2.1.14，SQLite 3.54.0 | `b082e8a72ad4ce908234eac970b09b7d328d16157cec34a3ebccfd9dfe2221c6` |

## 对应关系与证据

- [Microsoft.Data.Sqlite.Core](https://www.nuget.org/packages/Microsoft.Data.Sqlite.Core/10.0.16) 采用 MIT。两份微软包的 nuspec 指向 [dotnet/dotnet 70751fc](https://github.com/dotnet/dotnet/blob/70751fcf866e05a69b085a8d9e233b5da81aef80/src/source-manifest.json)，其中 efcore 映射到 [39e202b](https://github.com/dotnet/efcore/tree/39e202b6b11e054eb77cb36e1a78a07aa51eded3)。上游的 src 目录 Git 树与微软整合仓库该目录相同。成品使用 net8.0 资产。
- [SQLitePCL.raw 的维护提交 a897506](https://github.com/ericsink/SQLitePCL.raw/commit/a89750630f7f00038489eb41952c6edd9d189f60) 将版本设为 2.1.14。三个托管 DLL 均与 Directory.Build.props 中的文件版本 2.1.14.3207 相符。四份 NuGet 包未注明提交，故该映射为有版本证据的候选。保留 Apache-2.0 许可与 NOTICE.TXT。告知中的其他可选数据库后端不随应用提供。
- [SQLite 源码](https://www.sqlite.org/2026/sqlite-src-3540000.zip)的 manifest.uuid、[合并源码](https://www.sqlite.org/2026/sqlite-amalgamation-3540000.zip)和 DLL 内的源码标识均为 `be8d059e9a49089ab2dce5ed26dd87aaf598fdc5fbe0b107c0dd758464bcd5e3`。引擎见[公有领域声明](https://sqlite.org/copyright.html)。[原生包](https://www.nuget.org/packages/SQLitePCLRaw.lib.e_sqlite3/2.1.14)提供已编译 DLL。上游 nuspec 引用外部 cb2 产物，尚无该次完整原始编译命令及补丁记录。

## 随包材料

保留 Microsoft.Data.Sqlite 的 MIT 许可、SQLitePCLRaw 的 Apache-2.0 许可和完整 NOTICE。[Apache 软件基金会](https://www.apache.org/licenses/GPL-compatibility.html)说明 Apache-2.0 组件可以纳入 GPLv3 项目。下载成品的位置同时提供同版应用源码、播放内核源码、数据库源码和校验值，见 [GPLv3 第 1 条和第 6 条](https://opensource.org/license/gpl-3-0)。

数据库源码包另含的两个 GNU 构建脚本 `sqlite-src-3540000/autosetup/autosetup-config.guess` 和 `autosetup-config.sub` 保留上游 GPL-3.0-or-later 声明和附加许可。归档根目录的 `COPYING-GPL-3.0.txt` 提供完整许可正文。两个脚本均不进入 Windows 应用程序。

## 生成与复核

从项目源码根目录执行。使用 Python 3.11+ 和 curl.exe。默认首次从 GitHub、SQLite 及 NuGet 下载到 `.work/release-db-new/cache`，只读取并验证上游数据。若已有本地 NuGet 缓存，可以在首次和后续生成命令均指定 `--packages .work/packages`，此时只从指定目录取六份包。用同样的缓存路径加 `--offline` 即可离线复建。使用 `--cache` 可另选缓存。

```powershell
$version = ([xml](Get-Content -Raw src/AnimeDesk.csproj)).Project.PropertyGroup[0].Version
$db = "artifacts/Inputs-$version/YumeCream-$version-DatabaseSources.zip"
python -B build/database/Sources.py --version $version --output $db
if ($LASTEXITCODE) { throw '数据库源码打包失败' }
python -B build/database/Sources.py --version $version --verify-index $db
if ($LASTEXITCODE) { throw '数据库源码核验失败' }
```

生成或复核时可追加 `--portable <便携包路径>`，逐一核查五个 DLL，可重复指定。仅复核不联网，不需要依赖缓存。它比对本项目锁文件、版本、说明、清单及固定源码目录树的散列。包名中的版本参数用于标记应用发行版本，不能单独证明便携包版本。若更新依赖或上游重新生成 ZIP，先人工核对变化和许可，再更新固定值。

归档保留对应项目源码、构建输入、版本映射和六份原始 nuspec。上游源码按文件选取，未改动入选文件。排除了无关项目、测试数据库、签名密钥、预编译库和部分 CI 文件。解压后在根目录读取 `SHA256SUMS.txt`。同版应用源码内的 `build/database/Sources.py` 提供独立于归档自身的校验依据。

## 重建途径和局限

在独立目录解压，先审阅各项目构建文件。托管项目分别使用上游 global.json 指定的 SDK 和还原源。微软项目从 efcore 目录构建 `dotnet build src/Microsoft.Data.Sqlite.Core/Microsoft.Data.Sqlite.Core.csproj -c Release -f net8.0`。SQLitePCL.raw 从其 src 目录构建 SQLitePCLRaw.core、SQLitePCLRaw.provider.e_sqlite3、SQLitePCLRaw.bundle_e_sqlite3，依次选 netstandard2.0、net6.0-windows、netstandard2.0。创建空的同级 nupkgs 本地源并保留 NuGet 官方源，依赖中包括 Xamarin.Legacy.Sdk。使用 `-p:SignAssembly=false` 或自行签名，修改后须一起重建引用方。未实测这些托管项目的完整还原、签名或逐字节重建。

在 Visual Studio x64 开发者命令行进入 sqlite-amalgamation-3540000 后用 PowerShell 执行下列等效配置实验。

```powershell
$options = 'DEFAULT_FOREIGN_KEYS DQS=0 ENABLE_COLUMN_METADATA ENABLE_FTS3 ENABLE_FTS3_PARENTHESIS ENABLE_FTS4 ENABLE_FTS5 ENABLE_GEOPOLY ENABLE_MATH_FUNCTIONS ENABLE_PREUPDATE_HOOK ENABLE_RTREE ENABLE_SESSION ENABLE_SNAPSHOT LIKE_DOESNT_MATCH_BLOBS'.Split(' ')
$defines = $options | ForEach-Object { "/DSQLITE_$_" }
cl.exe /nologo /O2 /MT /LD '/DSQLITE_API=__declspec(dllexport)' @defines sqlite3.c /Fe:e_sqlite3.dll
```

本机实编后调用 sqlite3_sourceid 与 sqlite3_compileoption_get 比对，源码标识一致，52 个选项仅编译器版本不同，原包为 MSVC 1951，复建为 1940。结果不能证明未列出的选项、静态运行库、补丁或二进制完全一致。发布前仍须结合实际成品复核以上限制及对应源码义务。
