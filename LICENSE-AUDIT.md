# YumeCream 开源与成品分发审查

## 0.2.12 发行范围

源码和 Public 成品使用同一套发行规则。仓库可见性、发布草稿及标签由维护者另行管理。构建和校验脚本不执行发布操作。

| 对象 | 处理方式 |
| --- | --- |
| 项目源码 | 自有代码采用 [GPL-3.0-only](LICENSE)。保留构建脚本、图标、预览、许可和版本清单。排除用户资料、字体、播放 DLL 和运行时文件。 |
| Public 安装版、便携版 | 包含应用、启动器、五个数据库 DLL、声明和说明。安装器用 NSIS，运行时由用户从微软安装。 |
| MiSans | 用户确认小米协议后从小米获取或本机导入。程序验证原版字体和许可，副本只留在当前 Windows 用户的本机目录。 |
| 播放组件 | 用户独立选择本机自编组件，或从 [mpv 下载页](https://mpv.io/installation/)列出的第三方提供方直接获取。Public 无内置播放器 DLL、编解码库或其传递依赖。 |
| Personal 与内部 Lean | 仅用于维护者本机测试和自用。其依赖清单及以下自用构建记录与 Public 分开，不混入发布附件。 |

## MiSans 与界面资源

[小米许可第 2 条](https://hyperos.mi.com/font-download/MiSans字体知识产权许可协议.pdf)允许分发使用该字体创作的应用，要求在软件内标明使用情况，禁止改造字体、单独再分发或再许可字体。保留原版权和协议。已核对 4.009 的 Regular、Demibold、Semibold 三份原始文件、「设置 → 关于」、[字体说明](src/Fonts/README.md)及官方协议。Personal 自用版校验程序集资源和协议文件，仓库仅提供官方获取脚本及协议。

应用的 GPL 授权不涵盖字体。Public 的构建、运行及改版分发均无需打包字体。用户导入后，只有已核验的原版字重可在程序内使用。本地字体与播放组件均不进便携目录或资料备份。

没有为第三方代码添加例外或更改上游许可。即使权利人对自有部分作出额外许可，也无法自动改变同时分发的 GPL 播放组件或其他贡献者的条款。下游发布改版时使用不捆绑这些依赖的 Public。不要从已经导入过字体的用户目录收集交付文件。

项目 A4 图标原稿及派生资源见 [Art](src/Art/README.md)。保留制作来源，不主张生成素材具有独占性。[界面截图](docs/screenshots/README.md)使用空库或虚构的离线演示数据。海报为项目绘制的矢量图，横幅为生成插画，不使用真实海报、剧照或视频帧。图标、名称和商标在公开前由维护者确认。见 [OpenAI 使用条款](https://openai.com/policies/terms-of-use/)。

## 运行时、数据库与安装器

- 按[微软 Windows 文件表](https://github.com/dotnet/core/blob/main/license-information-windows.md)核对自带的 .NET 10.0.16。五个文件适用 [.NET Library License 第 3 条](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm)，另一个是 [Windows SDK 许可](https://learn.microsoft.com/en-us/legal/windows-sdk/license)所涉 D3D 编译器，参见[可再分发文件表](https://learn.microsoft.com/en-us/legal/windows-sdk/redist)。文件名列在[第三方声明](THIRD-PARTY.md#Windows-运行时)。外部用户接受相应保护条款、分发条件和责任尚未在自用安装版与便携版中落实。只附文本无法代替这些要求。
- Public 与 Lean 校验外部框架引用及依赖清单，拒收六个例外文件、其他运行时 DLL 和嵌入的字体。框架、字体由用户分别从其提供方取得。安装前请完整备份，已安装的自包含版需先卸载，保留个人资料。
- 六个 NuGet 包已核对锁定版本及缓存校验值，随附程序的五个数据库 DLL 与上游包一致。Microsoft.Data.Sqlite 使用 [MIT](https://github.com/dotnet/efcore/blob/main/LICENSE.txt)，SQLitePCLRaw 使用 [Apache-2.0](https://github.com/ericsink/SQLitePCL.raw)，[SQLite 核心](https://sqlite.org/copyright.html)为公有领域。本次核验引擎为 3.54.0。[数据库源码核验记录](build/database/README.md)说明如何归档并核对五个 DLL 和上游材料。已附完整 [NOTICE](licenses/SQLitePCLRaw-NOTICE.txt)。SQLitePCLRaw 提交按版本、构建号和上游维护记录追溯，NuGet 未明确声明确切提交，不能声称已复现原始编译。升级时另查扩展、NOTICE 和改动要求。
- [NSIS 3.13](https://nsis.sourceforge.io/License) 使用 zlib 压缩，保留原许可。未捆绑测试编码器和 7-Zip。不得把测试机文件夹整体作为发布附件。

## 自用构建记录 · 播放内核与对应源码

本节记录 Personal 和内部 Lean 携带的 35 个 DLL。以下材料不属于 Public 交付内容。

- [mpv](https://github.com/mpv-player/mpv/blob/afd386480c27e8556e9fdef503a9ca82ab754d4f/Copyright) 使用 GPL 构建。[FFmpeg](https://github.com/FFmpeg/FFmpeg/blob/a08586ab61540afbf523538f6896af8969a22483/LICENSE.md) 启用 GPL 与 version3，配置检查要求 nonfree 关闭。播放器动态链接自编库。测试视频编码使用的 x264 和 x265 不随应用分发。
- 核验了 7 个自编 DLL 和 28 个锁定运行库。内核目录包含 58 份许可和清单文件。额外提取了 [PCRE2 的 SLJIT](https://github.com/PCRE2Project/pcre2/blob/pcre2-10.50/LICENCE.md) 与 [HarfBuzz 的 Microsoft USE](https://github.com/harfbuzz/harfbuzz/blob/15.2.0/src/ms-use/COPYING) 原文。另附 Rust 标准库中 core_arch、core_simd 与 libm 的声明。逐组件证据见[内核分发核验](build/native/DISTRIBUTION.md)。
- [源码归档脚本](build/native/Sources.py)核对上游源码、MSYS2 构建记录和配方、补丁、Rust crate 及二进制清单。本次材料包括 3 个上游归档、30 条软件包记录、29 份对应配方、10 份补充配方及 38 个 Rust crate。应保留同一轮编译的清单、源码和工具版本。锁定散列用于校验一致性，不替代上游签名验证。
- shaderc 的构建记录指向 glslang 16.7.0、SPIRV-Tools 和 Headers 1.4.363.0、[GCC 16.2.0-7](https://repo.msys2.org/mingw/sources/mingw-w64-gcc-16.2.0-7.src.tar.zst)。静态运行库可能来自这套环境。对应于随包动态库的 16.2.0-9 另行保留，两套来源各自核对。
- libdovi 的构建记录与 [Rust 1.101.0-1](https://repo.msys2.org/mingw/sources/mingw-w64-rust-1.101.0-1.src.tar.zst) 对应。源码材料中已核对标准库入口、上游许可和 MSYS2 配方及补丁。随应用附加声明见 `licenses/native/supplementary/`。构建记录只能证明构建时安装了这些版本，无法单独证明静态链接的完整内容或各项许可例外均适用。
- **公开二进制前**，逐个记录静态或传递依赖、编译器运行库及排除的系统库所依据的条款，重点复核 shaderc、SPIRV-Tools、libdovi、Rust 标准库及 [GCC Runtime Library Exception](https://www.gnu.org/licenses/gcc-exception-3.1.html)的适用范围。动态导入表无法穷举这些内容。还需按发行地区确认编解码专利问题。
- 按 [GPLv3 第 1、5、6 条](https://opensource.org/license/gpl-3-0)，保留修改记录、无担保说明、版权和许可。选择网络分发时，在同一下载位置提供本版应用源码、播放依赖对应源码、数据库源码、所需补丁和可重建的构建与安装脚本，保证同等便利且不额外收费。仅链接上游分支或 GitHub 默认源码快照不足以说明覆盖完整。

## Public 交付清单

使用[打包说明](packaging/README.md)的默认流程。在同一位置提供两份 Public 成品、同版本项目 Source.zip、DatabaseSources.zip 和 SHA256SUMS.txt。数据库归档含构建工具的许可原文。保留各项来源、修改记录和 GPL 条款。完整源码应可持续取得，临时 Actions 附件不用于长期交付。

`build/PublicAssets.ps1` 拒绝不在清单中的文件、可疑路径、未匹配的二进制、缺少独立配置功能的程序集和错误版本源码。不得将已运行的程序目录、已下载的组件或 Personal 构建改名为 Public。

## 网络资料与发布边界

Bangumi 请求按[官方格式](https://github.com/bangumi/api/blob/master/docs-raw/user%20agent.md)标明开发者、应用、版本和主页。遵守[资料使用约定](https://bangumi.tv/about/copyright)。海报、剧照、评论等可能另有权利人，未纳入源码和构建附件。测试使用本地模拟响应和合成片段。用户导出的个人备份不能直接作为示例库。

每次发布均在新目录生成文件并检查提交、标签、依赖版本、许可哈希及两包差异。云端仅保存短期源码包、校验值及文字草稿。公开仓库和发布成品须分别确认。
