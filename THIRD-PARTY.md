# YumeCream 0.2.11 第三方声明

本清单适用于 Windows x64 安装版和便携版。默认版内嵌字体并自带运行时，Lean 版使用本机字体和运行时。两者均使用相同的播放内核。自有代码采用 [GPL-3.0-only](LICENSE)，第三方组件保留各自的版权和许可。当前为私有候选版，对外分发仍有[待核事项](LICENSE-AUDIT.md)。

## 播放内核

两种包均含 **35 个播放相关 DLL**。其中 7 个由项目从源码编译，另外 28 个来自锁定版本的 MSYS2 UCRT64 软件包。这里的数量不含 .NET、数据库或 Windows 系统组件。

| 组件 | 构建和许可依据 |
|---|---|
| [mpv 源码 `afd386480c27`](https://github.com/mpv-player/mpv/tree/afd386480c27e8556e9fdef503a9ca82ab754d4f) | `libmpv-2.dll`，使用 `-Dgpl=true`。mpv、MPlayer、mplayer2 项目及各文件贡献者的权利见[上游版权说明](https://github.com/mpv-player/mpv/blob/afd386480c27e8556e9fdef503a9ca82ab754d4f/Copyright)。mpv 默认整体许可为 GPL-2.0-or-later。 |
| [FFmpeg 源码 `a08586ab6154`](https://github.com/FFmpeg/FFmpeg/tree/a08586ab61540afbf523538f6896af8969a22483) | `avcodec-63.dll`、`avfilter-12.dll`、`avformat-63.dll`、`avutil-61.dll`、`swresample-7.dll`、`swscale-10.dll`。启用 `--enable-gpl --enable-version3`，未启用 nonfree，本次构建报告 GPL-3.0-or-later。见[上游许可说明](https://github.com/FFmpeg/FFmpeg/blob/a08586ab61540afbf523538f6896af8969a22483/LICENSE.md)。 |
| MSYS2 UCRT64 运行库 | 包括 libass 0.17.5-1、libplacebo 7.387.0-1、dav1d 1.5.5-1、FreeType 2.15.0-1、HarfBuzz 15.2.0-3 及其依赖。包级许可标记仅供定位，各文件和静态链接组件需分别核对。 |

随包可离线查阅以下材料。源码仓库通过 `build/native/core.py` 生成这些文件，参数与输入见 `build/native/ffmpeg.sh` 和 `build/native/lock.json`。

- `licenses/native-manifest.json` 记录源码归档、FFmpeg 参数、包来源、导入关系及各 DLL 的 SHA-256。请以对应包中 `files` 的条目核对实际文件。
- `licenses/native/INDEX.txt` 列出包版本和源码配方。该目录还保留 mpv 版权说明和许可、FFmpeg 许可说明及 GPL、LGPL 文本。
- `licenses/native/msys2/` 保存各包许可。另见 `licenses/native/supplementary/` 中 libass 的 ISC 许可、libdovi 的 Rust 依赖告知及 libplacebo、shaderc 相关声明。应用源码与内核源码材料分开准备，清单和配方链接本身不能证明对应源码完整。
- 另附 [PCRE2 中的 SLJIT 声明](licenses/pcre2-sljit.txt)及 [HarfBuzz 中的 Microsoft USE 声明](licenses/harfbuzz-ms-use.txt)。

- Rust 标准库补充原文见 [core_arch](licenses/rust-core-arch-MIT.txt)、[core_simd](licenses/rust-core-simd-MIT.txt) 和 [libm](licenses/rust-libm.txt)。一并保留可选代码的声明，不据此推定每项均已静态链接。

Portions of this software are copyright © 2026 The FreeType Project (https://freetype.org). All rights reserved.

This software is based in part on the work of the Independent JPEG Group.

## 界面字体

默认版使用小米 MiSans 字体。`YumeCream.dll` 内嵌 MiSans 4.009 的原始 Regular、Demibold 和 Semibold 字重。「设置 → 关于」注明字体使用情况。项目不改造、单独分发或再许可字体。请阅读[小米官方许可](https://hyperos.mi.com/font-download/MiSans字体知识产权许可协议.pdf)，默认版另附 `licenses/MiSans-Agreement.pdf`。源码仓库和 Lean 成品均不含字体文件。精简版的可选导入要求用户自行从小米取得原包并确认许可，只在本机使用。任何人都不能据本项目的 GPL 许可取得字体的再许可。

Copyright © 2020-2025 Beijing Xiaomi Mobile Software Co.,Ltd. All Rights Reserved.

## Windows 运行时

默认版携带 .NET 和 WindowsDesktop 10.0.16（WPF、Windows Forms）。随附 .NET Foundation and Contributors 的[运行时 MIT 文本](licenses/dotnet-MIT.txt)、[桌面运行时 MIT 文本](licenses/windowsdesktop-MIT.txt)和 [.NET 第三方告知](licenses/dotnet-NOTICES.txt)。[微软 Windows 逐文件说明](https://github.com/dotnet/core/blob/main/license-information-windows.md)另列以下组件。Lean 版不包含这些运行时组件。

| 包内文件 | 适用条款 |
|---|---|
| `coreclr.dll`、`Microsoft.DiaSymReader.Native.amd64.dll`、`PresentationNative_cor3.dll`、`vcruntime140_cor3.dll`、`wpfgfx_cor3.dll` | [Microsoft .NET Library License](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm) |
| `D3DCompiler_47_cor3.dll` | [Windows SDK License](https://learn.microsoft.com/en-us/legal/windows-sdk/license) |

## 番剧资料

在线资料由 [Bangumi 番组计划](https://bangumi.tv/) 提供。遵守[版权与引用约定](https://bangumi.tv/about/copyright)。图片和用户内容可能另有权利人。软件不随包提供这些资料，项目许可也不覆盖用户的缓存和备份。

## 数据库与打包工具

SQLitePCLRaw 的 [NOTICE](licenses/SQLitePCLRaw-NOTICE.txt) 保留完整上游内容。声明中提到的可选后端不代表随应用分发。应用使用 e_sqlite3。依赖源码见同版本 DatabaseSources.zip。

- Microsoft.Data.Sqlite 和 Microsoft.Data.Sqlite.Core 10.0.16，© Microsoft Corporation. All rights reserved. 还原包声明采用 MIT，见 [EF Core 许可](licenses/efcore-MIT.txt)。
- SQLitePCLRaw.core、bundle_e_sqlite3、provider.e_sqlite3 和 lib.e_sqlite3 2.1.14，Copyright 2014-2024 SourceGear, LLC。还原包声明采用 [Apache-2.0](licenses/Apache-2.0.txt)。SQLite 引擎另见[作者的公有领域说明](https://www.sqlite.org/copyright.html)。NuGet 依赖锁定在源码的 `src/packages.lock.json`。
- 安装程序由 NSIS 3.13 生成，使用 zlib 压缩。见 [NSIS 许可](licenses/nsis-COPYING.txt)。用于归档校验的 7-Zip 和生成测试片的 FFmpeg 命令行工具均未随应用安装。
