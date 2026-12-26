# YumeCream 开源与成品分发审查

2026 年 12 月 27 日更新。范围为 0.2.10 源码基线及随后主线的构建改进。原标签与已经打出的旧包保持原样。本文记录工程核验和发布决定，不能替代权利人授权或法律意见。

## 现阶段决定

| 对象 | 结论 | 依据和限制 |
| --- | --- | --- |
| 主线源码 | 可提交给维护者确认公开，仓库仍为私有 | 自有代码采用 [GPL-3.0-only](LICENSE)。包含构建脚本、图标、空库演示、许可和依赖清单。没有字体原文件、播放 DLL、运行时、缓存、个人视频或历史资料。 |
| 私用默认版 | 保留内嵌 MiSans 和自带 .NET，仅本地或临时私有验证 | 用户无需联网安装依赖。当前文档和安装流程不足以证明下游修改与再次分发同时满足全部许可。 |
| Lean 安装版及便携版 | 对外成品的候选路线，暂不公开 | 自行安装微软桌面运行时，应用只使用本机字体。继续携带播放内核，须随相应版本核对完整源码及声明。 |
| 旧安装包、旧标签及资料库 | 不进入新仓库 | 只保留旧版变更说明。不要从旧本地副本合并历史、推送标签或上传旧目录。 |

## MiSans 与界面资源

[小米许可第 2 条](https://hyperos.mi.com/font-download/MiSans字体知识产权许可协议.pdf)允许分发使用该字体创作的应用，要求在软件内标明使用情况，禁止改造字体、单独再分发或再许可字体。保留原版权和协议。已核对 4.009 的 Regular、Demibold、Semibold 三份原始文件、「设置 → 关于」、[字体说明](src/Fonts/README.md)及官方协议。默认版校验程序集资源和协议文件，仓库仅提供官方获取脚本及协议。

应用按 GPLv3 提供修改和再分发权。字体若作为同一程序集资源随修改后的程序再发行，是否属于独立汇集、如何兼顾字体限制和 GPLv3 第 5、7、10、12 条，不能仅凭允许嵌入得出结论。**下游构建**可以使用 `-Lean`，不取回或嵌入 MiSans，也不随应用分发字体。若选择自己嵌入，须独立核对使用和再分发条件，不能将字体标为 GPL。

项目 A4 图标原稿及派生资源见 [Art](src/Art/README.md)。保留制作来源，不主张生成素材具有独占性。首页示意图使用空库，不嵌入真实海报。图标、名称和商标在公开前由维护者确认。见 [OpenAI 使用条款](https://openai.com/policies/terms-of-use/)。

## 运行时、数据库与安装器

- 按[微软 Windows 文件表](https://github.com/dotnet/core/blob/main/license-information-windows.md)核对自带的 .NET 10.0.16。五个文件适用 [.NET Library License 第 3 条](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm)，另一个是 [Windows SDK 许可](https://learn.microsoft.com/en-us/legal/windows-sdk/license)所涉 D3D 编译器，参见[可再分发文件表](https://learn.microsoft.com/en-us/legal/windows-sdk/redist)。文件名列在[第三方声明](THIRD-PARTY.md#Windows-运行时)。外部用户接受相应保护条款、分发条件和责任尚未在默认安装版与便携版中落实。只附文本无法代替这些要求。
- Lean 校验外部框架引用及依赖清单，拒收六个例外文件、其他运行时 DLL 和嵌入的字体。框架、字体由用户分别从其提供方取得。安装前请完整备份，已安装的自包含版需先卸载，保留个人资料。
- 六个 NuGet 包已核对锁定版本及缓存校验值，随附程序的五个数据库 DLL 与上游包一致。Microsoft.Data.Sqlite 使用 [MIT](https://github.com/dotnet/efcore/blob/main/LICENSE.txt)，SQLitePCLRaw 使用 [Apache-2.0](https://github.com/ericsink/SQLitePCL.raw)，[SQLite 核心](https://sqlite.org/copyright.html)为公有领域。本次核验引擎为 3.54.0。升级时另查扩展、NOTICE 和改动要求。
- [NSIS 3.13](https://nsis.sourceforge.io/License) 使用 zlib 压缩，保留原许可。未捆绑测试编码器和 7-Zip。不得把测试机文件夹整体作为发布附件。

## 播放内核与对应源码

- [mpv](https://github.com/mpv-player/mpv/blob/afd386480c27e8556e9fdef503a9ca82ab754d4f/Copyright) 使用 GPL 构建。[FFmpeg](https://github.com/FFmpeg/FFmpeg/blob/a08586ab61540afbf523538f6896af8969a22483/LICENSE.md) 启用 GPL 与 version3，配置检查要求 nonfree 关闭。播放器动态链接自编库。测试视频编码使用的 x264 和 x265 不随应用分发。
- 核验了 7 个自编 DLL 和 28 个锁定运行库。内核目录包含 58 份许可和清单文件。额外提取了 [PCRE2 的 SLJIT](https://github.com/PCRE2Project/pcre2/blob/pcre2-10.50/LICENCE.md) 与 [HarfBuzz 的 Microsoft USE](https://github.com/harfbuzz/harfbuzz/blob/15.2.0/src/ms-use/COPYING) 原文。两份文件加入主线后重新打包才生效。
- [源码归档脚本](build/native/Sources.py)核对上游源码、MSYS2 构建记录和配方、补丁、Rust crate 及二进制清单。本次材料包括 3 个上游归档、30 条软件包记录、29 份对应配方、10 份补充配方及 38 个 Rust crate。应保留同一轮编译的清单、源码和工具版本。锁定散列用于校验一致性，不替代上游签名验证。
- shaderc 的构建记录指向 glslang 16.7.0、SPIRV-Tools 和 Headers 1.4.363.0、[GCC 16.2.0-7](https://repo.msys2.org/mingw/sources/mingw-w64-gcc-16.2.0-7.src.tar.zst)。静态运行库可能来自这套环境。对应于随包动态库的 16.2.0-9 另行保留，两套来源各自核对。
- libdovi 的构建记录与 [Rust 1.101.0-1](https://repo.msys2.org/mingw/sources/mingw-w64-rust-1.101.0-1.src.tar.zst) 对应。源码材料中已核对标准库入口、上游许可和 MSYS2 配方及补丁。随应用附加声明见 `licenses/native/supplementary/`。构建记录只能证明构建时安装了这些版本，无法单独证明静态链接的完整内容或各项许可例外均适用。
- **公开二进制前**，逐个记录静态或传递依赖、编译器运行库及排除的系统库所依据的条款，重点复核 shaderc、SPIRV-Tools、libdovi、Rust 标准库及 [GCC Runtime Library Exception](https://www.gnu.org/licenses/gcc-exception-3.1.html)的适用范围。动态导入表无法穷举这些内容。还需按发行地区确认编解码专利问题。
- 按 [GPLv3 第 1、5、6 条](https://opensource.org/license/gpl-3-0)，保留修改记录、无担保说明、版权和许可。选择网络分发时，在同一下载位置提供本版应用源码、播放依赖对应源码、所需补丁和可重建的构建与安装脚本，保证同等便利且不额外收费。仅链接上游分支或 GitHub 默认源码快照不足以说明覆盖完整。

## 网络资料与发布边界

Bangumi 请求按[官方格式](https://github.com/bangumi/api/blob/master/docs-raw/user%20agent.md)标明开发者、应用、版本和主页。遵守[资料使用约定](https://bangumi.tv/about/copyright)。海报、剧照、评论等可能另有权利人，未纳入源码和构建附件。测试使用本地模拟响应和合成片段。用户导出的个人备份不能直接作为示例库。

每次发布均在新目录生成文件并检查提交、标签、依赖版本、许可哈希、内核清单及两包差异。云端仅保存短期源码包、校验值及文字草稿。公开仓库和发布成品须分别确认。
