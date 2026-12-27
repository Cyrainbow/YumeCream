# YumeCream 0.2.18 第三方声明

自有代码采用 [GPL-3.0-only](LICENSE)，第三方材料保留原有版权和许可。

## 播放内核

安装包与便携包都包含 **35 个播放相关 DLL**。其中 7 个由项目从源码编译，另外 28 个来自锁定版本的 MSYS2 UCRT64 软件包。这里的数量不含 .NET、数据库或 Windows 系统组件。

| 组件 | 构建和许可依据 |
|---|---|
| [mpv 源码 `afd386480c27`](https://github.com/mpv-player/mpv/tree/afd386480c27e8556e9fdef503a9ca82ab754d4f) | `libmpv-2.dll`，使用 `-Dgpl=true`。mpv、MPlayer、mplayer2 项目及各文件贡献者的权利见[上游版权说明](https://github.com/mpv-player/mpv/blob/afd386480c27e8556e9fdef503a9ca82ab754d4f/Copyright)。mpv 默认整体许可为 GPL-2.0-or-later。 |
| [FFmpeg 源码 `a08586ab6154`](https://github.com/FFmpeg/FFmpeg/tree/a08586ab61540afbf523538f6896af8969a22483) | `avcodec-63.dll`、`avfilter-12.dll`、`avformat-63.dll`、`avutil-61.dll`、`swresample-7.dll`、`swscale-10.dll`。启用 `--enable-gpl --enable-version3`，未启用 nonfree，本次构建报告 GPL-3.0-or-later。见[上游许可说明](https://github.com/FFmpeg/FFmpeg/blob/a08586ab61540afbf523538f6896af8969a22483/LICENSE.md)。 |
| MSYS2 UCRT64 运行库 | 包括 libass 0.17.5-1、libplacebo 7.387.0-1、dav1d 1.5.5-1、FreeType 2.15.0-1、HarfBuzz 15.2.0-3 及其依赖。包级许可标记仅供定位，各文件和静态链接组件需分别核对。 |

两个包均可离线查阅以下材料。源码仓库通过 `build/native/core.py` 生成这些文件，参数与输入见 `build/native/ffmpeg.sh` 和 `build/native/lock.json`。

- `licenses/native-manifest.json` 记录源码归档、FFmpeg 参数、包来源、导入关系及各 DLL 的 SHA-256。请以对应包中 `files` 的条目核对实际文件。
- `licenses/native/INDEX.txt` 列出包版本和源码配方。该目录还保留 mpv 版权说明和许可、FFmpeg 许可说明及 GPL、LGPL 文本。
- `licenses/native/msys2/` 保存各包许可。另见 `licenses/native/supplementary/` 中 libass 的 ISC 许可、libdovi 的 Rust 依赖告知及 libplacebo、shaderc 相关声明。内核源码材料见同版 CoreSources.zip，另附[补充版权声明](licenses/native-extra-NOTICES.txt)。
- 另附 [PCRE2 中的 SLJIT 声明](licenses/pcre2-sljit.txt)及 [HarfBuzz 中的 Microsoft USE 声明](licenses/harfbuzz-ms-use.txt)。

- Rust 标准库补充原文见 [core_arch](licenses/rust-core-arch-MIT.txt)、[core_simd](licenses/rust-core-simd-MIT.txt) 和 [libm](licenses/rust-libm.txt)。一并保留可选代码的声明，不据此推定每项均已静态链接。

Portions of this software are copyright © 2026 The FreeType Project (https://freetype.org). All rights reserved.

This software is based in part on the work of the Independent JPEG Group.

## 界面字体

默认字体采用 [Adobe Source Han Sans CN 2.005R](https://github.com/adobe-fonts/source-han-sans/releases/tag/2.005R) 原版 Regular、Medium 和 Bold。Copyright 2014–2025 Adobe。三个字重保留 SIL Open Font License 1.1，完整版权、保留字体名称和许可见 [SourceHanSans-OFL.txt](licenses/SourceHanSans-OFL.txt)。

应用不打包小米字体。「设置 → 关于」注明字体使用情况。用户确认[小米官方许可](https://hyperos.mi.com/font-download/MiSans字体知识产权许可协议.pdf)后，可从小米官网或本机导入 MiSans 4.009 的原始 Regular、Demibold 和 Semibold 字重。字体和协议在本机校验并保存。应用许可不授予字体再许可权。

Copyright © 2020-2025 Beijing Xiaomi Mobile Software Co.,Ltd. All Rights Reserved.

## Windows 运行时

使用用户安装的微软 .NET 10 桌面运行时 x64。启动器由 .NET SDK 生成，随附 .NET Foundation and Contributors 的[运行时 MIT 文本](licenses/dotnet-MIT.txt)、[桌面运行时 MIT 文本](licenses/windowsdesktop-MIT.txt)和 [.NET 第三方告知](licenses/dotnet-NOTICES.txt)。

## 番剧资料

在线资料由 [Bangumi 番组计划](https://bangumi.tv/) 提供。遵守[版权与引用约定](https://bangumi.tv/about/copyright)。图片和用户内容可能另有权利人。软件不随包提供这些资料，项目许可也不覆盖用户的缓存和备份。

## 数据库与打包工具

SQLitePCLRaw 的 [NOTICE](licenses/SQLitePCLRaw-NOTICE.txt) 保留完整上游内容。声明中提到的可选后端不代表随应用分发。应用使用 e_sqlite3。依赖源码见同版本 DatabaseSources.zip。

- Microsoft.Data.Sqlite 和 Microsoft.Data.Sqlite.Core 10.0.16，© Microsoft Corporation. All rights reserved. 还原包声明采用 MIT，见 [EF Core 许可](licenses/efcore-MIT.txt)。
- SQLitePCLRaw.core、bundle_e_sqlite3、provider.e_sqlite3 和 lib.e_sqlite3 2.1.14，Copyright 2014-2024 SourceGear, LLC。还原包声明采用 [Apache-2.0](licenses/Apache-2.0.txt)。SQLite 引擎另见[作者的公有领域说明](https://www.sqlite.org/copyright.html)。NuGet 依赖锁定在源码的 `src/packages.lock.json`。
- 安装程序由 NSIS 3.13 生成，使用 zlib 压缩。见 [NSIS 许可](licenses/nsis-COPYING.txt)。用于归档校验的 7-Zip 和生成测试片的 FFmpeg 命令行工具均未随应用安装。
