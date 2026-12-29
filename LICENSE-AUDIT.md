# YumeCream 开源与成品核验

## 0.2.19 发行范围

项目自有代码采用 [GPL-3.0-only](LICENSE)。应用、播放库及数据库依赖源码分别归档。安装包和便携包使用相同的应用二进制、播放库、数据库文件和声明。用户资料、视频、MiSans、系统运行时和测试工具均不进入程序包。

## 字体与界面资源

默认随包提供 Adobe [思源黑体 2.005R](https://github.com/adobe-fonts/source-han-sans/releases/tag/2.005R) 的简体中文原版 Regular、Medium、Bold。保留 [SIL OFL 1.1 许可和版权声明](licenses/SourceHanSans-OFL.txt)。应用的 GPL 许可不改变字体许可。构建脚本和最终应用资源核对这三个文件的 SHA-256，排除私有字体和未审核的资源。

MiSans 由用户按[小米许可](https://hyperos.mi.com/font-download/MiSans字体知识产权许可协议.pdf)从小米获取，或在本机导入。原始文件、字重及使用说明见[字体说明](src/Fonts/README.md)。原版及修改版构建均无需 MiSans 文件，项目许可也不授予字体的再许可权。不要从用户目录收集发行文件。

项目「奶油云朵 01」图标原稿及派生资源见 [Art](src/Art/README.md)。保留制作来源，不主张生成素材具有独占性。[界面截图](docs/screenshots/README.md)使用空库或虚构的离线演示数据。海报为项目绘制的矢量图，横幅为生成插画，不使用真实海报、剧照或视频帧。图标、名称和商标在公开前由维护者确认。见 [OpenAI 使用条款](https://openai.com/policies/terms-of-use/)。

## 运行时、数据库与安装器

- 程序使用用户安装的微软 .NET 10 桌面运行时 x64。打包时校验外部框架引用和依赖清单，排除额外运行库和未审查的嵌入字体。
- 六个 NuGet 包已核对锁定版本及缓存校验值，随附程序的五个数据库 DLL 与上游包一致。Microsoft.Data.Sqlite 使用 [MIT](https://github.com/dotnet/efcore/blob/main/LICENSE.txt)，SQLitePCLRaw 使用 [Apache-2.0](https://github.com/ericsink/SQLitePCL.raw)，[SQLite 核心](https://sqlite.org/copyright.html)为公有领域。本次核验引擎为 3.54.0。[数据库源码核验记录](build/database/README.md)说明如何归档并核对五个 DLL 和上游材料。已附完整 [NOTICE](licenses/SQLitePCLRaw-NOTICE.txt)。SQLitePCLRaw 提交按版本、构建号和上游维护记录追溯，NuGet 未明确声明确切提交，不能声称已复现原始编译。升级时另查扩展、NOTICE 和改动要求。
- [NSIS 3.13](https://nsis.sourceforge.io/License) 使用 zlib 压缩，保留原许可。未捆绑测试编码器和 7-Zip。不得把测试机文件夹整体作为发布附件。

## 播放内核与对应源码

- [mpv](https://github.com/mpv-player/mpv/blob/afd386480c27e8556e9fdef503a9ca82ab754d4f/Copyright) 使用 GPL 构建。[FFmpeg](https://github.com/FFmpeg/FFmpeg/blob/a08586ab61540afbf523538f6896af8969a22483/LICENSE.md) 启用 GPL 与 version3，配置检查要求 nonfree 关闭。播放器动态链接自编库。测试视频编码使用的 x264 和 x265 不随应用分发。
- 核验了 7 个自编 DLL 和 28 个锁定运行库。内核目录包含 58 份许可文件和 1 份清单文件。额外提取了 [PCRE2 的 SLJIT](https://github.com/PCRE2Project/pcre2/blob/pcre2-10.50/LICENCE.md) 与 [HarfBuzz 的 Microsoft USE](https://github.com/harfbuzz/harfbuzz/blob/15.2.0/src/ms-use/COPYING) 原文。另附 Rust 标准库中 core_arch、core_simd 与 libm 的声明。逐组件证据见[内核分发核验](build/native/DISTRIBUTION.md)。
- [源码归档脚本](build/native/Sources.py)核对上游源码、MSYS2 构建记录和配方、补丁、Rust crate 及二进制清单。本次材料包括 3 个上游归档、30 条软件包记录、29 份对应配方、10 份补充配方及 38 个 Rust crate。应保留同一轮编译的清单、源码和工具版本。锁定散列用于校验一致性，不替代上游签名验证。
- shaderc 的构建记录指向 glslang 16.7.0、SPIRV-Tools 和 Headers 1.4.363.0、[GCC 16.2.0-7](https://repo.msys2.org/mingw/sources/mingw-w64-gcc-16.2.0-7.src.tar.zst)。静态运行库可能来自这套环境。对应于随包动态库的 16.2.0-9 另行保留，两套来源各自核对。
- libdovi 的构建记录与 [Rust 1.101.0-1](https://repo.msys2.org/mingw/sources/mingw-w64-rust-1.101.0-1.src.tar.zst) 对应。源码材料中已核对标准库入口、上游许可和 MSYS2 配方及补丁。随应用附加声明见 `licenses/native/supplementary/`。构建记录只能证明构建时安装了这些版本，无法单独证明静态链接的完整内容或各项许可例外均适用。
- 静态依赖与补充声明见[逐项记录](build/native/DISTRIBUTION.md)和[额外版权原文](licenses/native-extra-NOTICES.txt)。修改播放库后应同步重建清单和应用，保留相应源码、补丁、声明和安装脚本。动态导入表无法证明所有静态链接内容，许可检查也不覆盖所有发行地区的编解码专利。
- 按 [GPLv3 第 1、5、6 条](https://opensource.org/license/gpl-3-0)，保留修改记录、无担保说明、版权和许可。选择网络分发时，在同一下载位置提供本版应用源码、播放依赖对应源码、数据库源码、所需补丁和可重建的构建与安装脚本，保证同等便利且不额外收费。仅链接上游分支或 GitHub 默认源码快照不足以说明覆盖完整。

## 交付清单

按[打包说明](packaging/README.md)在同一位置提供两个 Windows 包、项目 Source.zip、CoreSources.zip、DatabaseSources.zip 和 SHA256SUMS.txt。保留对应版本的完整源码，不能只提供短期 Actions 附件或上游链接。`build/PublicAssets.ps1` 核对提交、版本、依赖归档、程序集清单、声明和文件清单。

## 网络资料与发布边界

Bangumi 请求按[官方格式](https://github.com/bangumi/api/blob/master/docs-raw/user%20agent.md)标明开发者、应用、版本和主页。遵守[资料使用约定](https://bangumi.tv/about/copyright)。海报、剧照、评论等可能另有权利人，未纳入源码和构建附件。测试使用本地模拟响应和合成片段。用户导出的个人备份不能直接作为示例库。

每次发布均在新目录生成文件并检查提交、标签、依赖版本、许可哈希及两包差异。云端仅保存短期源码包、校验值及文字草稿。公开仓库和发布成品须分别确认。
