# Windows x64 播放内核分发核验

适用范围为 YumeCream 0.2.12 自用构建 的 [内核锁定版本](lock.json) 与 [交付清单](payload.json)。Personal 和内部 Lean 共用这套内核。[项目许可审查](../../LICENSE-AUDIT.md)另行处理应用、字体、安装器及桌面运行时。以下记录工程证据及其边界，不能据此单独批准公开发行。

## 如何对应成品与源码

1. 在安装包和便携包内找到 `licenses/native-manifest.json`。逐项核对 `files` 中 35 个 DLL 的 SHA-256，检查 `dependencies` 的普通导入和延迟导入，确认两种包与同一轮内核源码包根目录的 `manifest.json` 一致。[成品检查](../../tests/NativeCore/VerifyPackages.ps1)和[发布材料核对](../PrepareAssets.ps1)分别负责成品与源包验证。
2. 核对内核源码包的 `sources.json`。3 个上游归档分别为 mpv、FFmpeg 和 Meson。MSYS2 的 30 条软件包记录对应 29 份源包配方，两个 GCC 运行库共享一份。另有 10 份补充配方和 38 个 Rust crate。配方包括相应补丁与构建脚本。核对 [Sources.py](Sources.py) 中的锁定值，按[构建说明](README.md)复验归档。
3. `verified_buildinfo` 表示源包的 PKGBUILD 哈希与锁定二进制包的 `.BUILDINFO` 相符。`installed_for` 仅表示构建环境安装过该版本。同一配方可同时有两类记录。两者都不能证明最终保留了哪些静态目标文件。
4. 核对两种成品中的 `licenses/native/`、`licenses/native/supplementary/` 和主程序 `licenses/`。主程序另存 [SLJIT](../../licenses/pcre2-sljit.txt)、[Microsoft USE](../../licenses/harfbuzz-ms-use.txt) 及下文三份 Rust 原文。仅核对内核目录会漏查这些材料。

## 随包组件

下表覆盖 7 个自编 DLL 和 28 个 MSYS2 DLL。名称省略后缀 `.dll`。许可按组件核查，软件包元数据可能还包括未交付的工具、示例和文档。

| 成品文件 | 核对依据与处理 |
| --- | --- |
| libmpv-2 | [mpv Copyright](https://github.com/mpv-player/mpv/blob/afd386480c27e8556e9fdef503a9ca82ab754d4f/Copyright)。启用 GPL，按 GPLv2 或以后版本中的 GPLv3 组合分发。 |
| avcodec-63、avfilter-12、avformat-63、avutil-61、swresample-7、swscale-10 | [FFmpeg LICENSE](https://github.com/FFmpeg/FFmpeg/blob/a08586ab61540afbf523538f6896af8969a22483/LICENSE.md) 与 [配置](ffmpeg.sh)。启用 GPL 和 version3，未启用 nonfree。测试片生成器的外部编码器不在交付清单内。 |
| libgcc_s_seh-1、libstdc++-6 | GCC 运行库。分别保留 GPLv3 和 Runtime Library Exception 3.1，适用条件见下节。 |
| libwinpthread-1、libz-1、zlib1 | 按 winpthreads 的 MIT、BSD 及 zlib 原文保留声明。MinGW CRT 与头文件中可能进入成品的代码另核对 `msys2/crt` 及 `msys2/headers`。 |
| libglib-2.0-0、libiconv-2、libintl-8、libfribidi-0、libgraphite2、libplacebo-387 | 核对各库的 LGPL 条款及附加声明，保留对应源码、补丁和替换兼容 DLL 的能力。libintl 对照 gettext-runtime 中的库文件。 |
| libass-9、libharfbuzz-0、libfreetype-6、libfontconfig-1、libunibreak-7 | 保留 [libass 原文](notices/libass-0.17.5-COPYING.txt)、HarfBuzz 和 Microsoft USE 声明、Fontconfig 各权利人声明及 libunibreak 条款。FreeType 提供 FTL 或 GPLv2 及以后版本的选择，按 GPLv3 组合时保留相应原文。 |
| libbrotlicommon、libbrotlidec、libbz2-1、libdav1d-7、libexpat-1、liblcms2-2、libpcre2-8-0、libpng16-16 | 分别匹配 brotli、bzip2、dav1d、expat、lcms2、pcre2、libpng 的随包许可。保留 PCRE2 内 SLJIT 的独立声明。核对 lcms2 的库和工具各自条款。 |
| libshaderc_shared、libspirv-cross-c-shared、vulkan-1 | 核对 shaderc、SPIRV-Cross 和 Vulkan Loader 的 Apache 2.0 等上游原文。包含的头文件与静态依赖单独处理。 |
| libdovi | 保留 dolby_vision 的 MIT 原文、Rust 依赖声明及标准库相关许可。 |

## GCC 与 shaderc

随包的 libgcc、libstdc++ 均来自 [GCC 16.2.0-9](https://repo.msys2.org/mingw/sources/mingw-w64-gcc-16.2.0-9.src.tar.zst)。两份构建记录对应的 PKGBUILD SHA-256 为 `14976d9a87ffd9edb7f0cf34c9c0de17d280ffa987422b2a055a8c8eb4b15f3b`。两个运行库许可目录分别需有 `COPYING3` 和 `COPYING.RUNTIME`。

按 [GCC Runtime Library Exception 3.1](https://gcc.gnu.org/onlinedocs/libstdc++/manual/license.html)，额外许可仅适用于带相应声明的运行库文件。与独立模块组合时，全部目标代码须由符合条件的编译过程产生。使用 GCC 时，应核查参与该过程的软件及处理 GCC 中间表示的插件是否符合条款。未使用基于 GCC 的作品的编译过程也可能符合条件。此例外不改变其他库的许可。这里保留了 GCC 运行库对应源码和配方，避免仅凭编译器名称推定例外适用。

libplacebo 的导入表同时包含两个 GCC 运行库、libdovi、shaderc、SPIRV-Cross 和 Vulkan Loader。shaderc 自身没有动态导入这两个 GCC 运行库。[shaderc v2026.5 的构建目标](https://github.com/google/shaderc/blob/v2026.5/libshaderc/CMakeLists.txt)及[编译选项](https://github.com/google/shaderc/blob/v2026.5/cmake/utils.cmake)表明 MinGW 构建有静态引入 GCC 运行库的可能。为此另保留其构建环境中的 [GCC 16.2.0-7](https://repo.msys2.org/mingw/sources/mingw-w64-gcc-16.2.0-7.src.tar.zst)。两个版本的上游 GCC 压缩包相同，MSYS2 配方须分别保留。

shaderc 的构建环境使用 glslang 16.7.0-1、SPIRV-Tools 和 SPIRV-Headers 1.4.363.0-1。不要用其他组件涉及的 1.4.370.0-1 覆盖。保留 glslang 多方版权、[补充声明](notices/libplacebo-shaderc-NOTICES.txt)中的 SPIRV-Headers、xxHash、fast_float、glad，以及 Vulkan 头文件对应版本。按 [Apache 2.0 第 4 条](https://www.apache.org/licenses/LICENSE-2.0)核对许可副本、修改标记和上游适用的 NOTICE 内容。

## libdovi 与 Rust

[libdovi 3.5.0-1](https://repo.msys2.org/mingw/sources/mingw-w64-libdovi-3.5.0-1.src.tar.zst) 的构建记录含 cargo-c 0.10.28-1 和 [Rust 1.101.0-1](https://repo.msys2.org/mingw/sources/mingw-w64-rust-1.101.0-1.src.tar.zst)。配方使用全部特性与冻结依赖。按 [dolby_vision 锁文件](https://github.com/quietvoid/dovi_tool/blob/libdovi-3.5.0/dolby_vision/Cargo.lock)排除 criterion 测试分支后，结合 [Rust 标准库锁文件](https://github.com/rust-lang/rust/blob/1.101.0/library/Cargo.lock)，核对 [38 份 crate 与许可](notices/libdovi-RUST-NOTICES.txt)。其中部分只在构建时运行。DLL 字符串可以佐证部分版本，未发现路径不能证明未链接。

[Rust core](https://github.com/rust-lang/rust/blob/1.101.0/library/core/src/lib.rs) 通过路径直接纳入 core_arch 和 core_simd，二者有独立的 MIT 版权声明。[compiler-builtins](https://github.com/rust-lang/rust/blob/1.101.0/library/compiler-builtins/compiler-builtins/Cargo.toml) 还涉及 LLVM 例外及多项条款。除 Rust 根许可及补充声明外，按同一 Rust 源包保留以下文件。收录 libm 声明是保守处理，不能据此推断具体数学函数已进入 DLL。

| 原始文件 | 随应用分发的副本 |
| --- | --- |
| [core_arch/LICENSE-MIT](https://github.com/rust-lang/rust/blob/1.101.0/library/stdarch/crates/core_arch/LICENSE-MIT) | [rust-core-arch-MIT.txt](../../licenses/rust-core-arch-MIT.txt) |
| [core_simd/LICENSE-MIT](https://github.com/rust-lang/rust/blob/1.101.0/library/portable-simd/crates/core_simd/LICENSE-MIT) | [rust-core-simd-MIT.txt](../../licenses/rust-core-simd-MIT.txt) |
| [libm/LICENSE.txt](https://github.com/rust-lang/rust/blob/1.101.0/library/compiler-builtins/libm/LICENSE.txt) | [rust-libm.txt](../../licenses/rust-libm.txt) |

## 公开成品前的核验边界

- 向分发方取得 shaderc、libdovi 的实际编译参数、链接映射及编译插件记录，或按锁定配方自行构建并保存这些证据。对 Rust 另保留目标平台与实际特性下的依赖树。重新构建的证据只适用于能够对应的产物。若更换 DLL，更新锁定值、声明、源包和成品测试结果。
- 按 [GPLv3 第 1 条和第 4 至 6 条](https://gcc.gnu.org/onlinedocs/libstdc++/manual/appendix_gpl.html)核对完整对应源码和交付方式。网络发布时，在成品下载处同时提供同版本应用源码、内核源码及构建安装所需脚本的访问方式，避免依赖短期构建缓存。
- 清单 `windows` 中的 Windows API 集、UCRT 与系统 DLL 由目标系统提供。按系统库定义核对供应方式、接口和作用，再判断是否排除。检查运行时加载及安装器额外带入的文件。随包提供的 Vulkan Loader、MinGW 运行库等已纳入核对范围。
- 另行评估目标地区的编解码专利、商标及其他分发条件。上游源码和许可副本的完整性检查无法给出这些结论。
