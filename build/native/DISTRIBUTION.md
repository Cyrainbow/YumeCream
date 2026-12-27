# Windows x64 播放内核分发核验

YumeCream 0.2.18 的安装包和便携包使用同一套 Windows x64 内核。项目从源码编译 FFmpeg 与 libmpv，另带锁定版本的 MSYS2 UCRT64 依赖。应用与内核组成的整体按 GPLv3 交付，各上游文件保留各自许可和声明。见[构建输入](lock.json)、[交付清单](payload.json)和[项目许可审查](../../LICENSE-AUDIT.md)。

## 如何对应成品与源码

1. 在安装包和便携包内找到 `licenses/native-manifest.json`。逐项核对 `files` 中 35 个 DLL 的 SHA-256，检查 `dependencies` 的普通导入和延迟导入，确认两种包与同一轮内核源码包根目录的 `manifest.json` 一致。[成品检查](../../tests/NativeCore/VerifyPackages.ps1)和[发布材料核对](../PrepareAssets.ps1)分别负责成品与源包验证。
2. 核对内核源码包的 `sources.json`。3 个上游归档分别为 mpv、FFmpeg 和 Meson。MSYS2 的 30 条软件包记录对应 29 份源包配方，两个 GCC 运行库共享一份。另有 10 份补充配方和 38 个 Rust crate。配方包括相应补丁与构建脚本。核对 [Sources.py](Sources.py) 中的锁定值，按[构建说明](README.md)复验归档。
3. `verified_buildinfo` 表示源包的 PKGBUILD 哈希与锁定二进制包的 `.BUILDINFO` 相符。`installed_for` 仅表示构建环境安装过该版本。后文单独记录 10 份补充配方的复核。同一配方可同时有两类记录。两者都不能单独证明最终保留了哪些静态目标文件。
4. 核对两种成品中的 `licenses/native/`、`licenses/native/supplementary/` 和主程序 `licenses/`。主程序另存 [SLJIT](../../licenses/pcre2-sljit.txt)、[Microsoft USE](../../licenses/harfbuzz-ms-use.txt)、[内核文件级声明](../../licenses/native-extra-NOTICES.txt)及下文三份 Rust 原文。核对项目源码与两种成品时保留这些文件。

## 随包组件

下表覆盖 7 个自编 DLL 和 28 个 MSYS2 DLL。名称省略后缀 `.dll`。许可按组件核查，软件包元数据可能还包括未交付的工具、示例和文档。

| 成品文件 | 核对依据与处理 |
| --- | --- |
| libmpv-2 | [mpv Copyright](https://github.com/mpv-player/mpv/blob/afd386480c27e8556e9fdef503a9ca82ab754d4f/Copyright)。启用 GPL，按 GPLv2 或以后版本中的 GPLv3 组合分发。 |
| avcodec-63、avfilter-12、avformat-63、avutil-61、swresample-7、swscale-10 | [FFmpeg LICENSE](https://github.com/FFmpeg/FFmpeg/blob/a08586ab61540afbf523538f6896af8969a22483/LICENSE.md) 与 [配置](ffmpeg.sh)。启用 GPL 和 version3，未启用 nonfree。测试片生成器的外部编码器不在交付清单内。 |
| libgcc_s_seh-1、libstdc++-6 | GCC 运行库。分别保留 GPLv3 和 Runtime Library Exception 3.1，适用条件见下节。 |
| libwinpthread-1、libz-1、zlib1 | 按 winpthreads 的 MIT、BSD 及 zlib 原文保留声明。MinGW CRT 与头文件中可能进入成品的代码另核对 `msys2/crt` 及 `msys2/headers`。 |
| libglib-2.0-0、libiconv-2、libintl-8、libfribidi-0、libgraphite2、libplacebo-387 | 核对各库的 LGPL 条款及附加声明。随同应用源码提供库源码、补丁及下文重新构建应用的步骤。libintl 对照 gettext-runtime 中的库文件。 |
| libass-9、libharfbuzz-0、libfreetype-6、libfontconfig-1、libunibreak-7 | 保留 [libass 原文](notices/libass-0.17.5-COPYING.txt)、HarfBuzz 和 Microsoft USE 声明、Fontconfig 各权利人声明及 libunibreak 条款。FreeType 提供 FTL 或 GPLv2 及以后版本的选择，按 GPLv3 组合时保留相应原文。 |
| libbrotlicommon、libbrotlidec、libbz2-1、libdav1d-7、libexpat-1、liblcms2-2、libpcre2-8-0、libpng16-16 | 分别匹配 brotli、bzip2、dav1d、expat、lcms2、pcre2、libpng 的随包许可。保留 PCRE2 内 SLJIT 的独立声明。核对 lcms2 的库和工具各自条款。 |
| libshaderc_shared、libspirv-cross-c-shared、vulkan-1 | 核对 shaderc、SPIRV-Cross 和 Vulkan Loader 的 Apache 2.0 等上游原文。包含的头文件与静态依赖单独处理。 |
| libdovi | 保留 dolby_vision 的 MIT 原文、Rust 依赖声明及标准库相关许可。 |

## 源文件内的独立许可

[补充文件](../../licenses/native-extra-NOTICES.txt)列出上游文件相对路径、归档哈希和声明。分组时合并相同条款并保留各方署名。更新依赖须重新提取适用文本，并更新[成品检查](../LicenseCheck.ps1)中的哈希。

- mpv 的 `audio/filter/af_scaletempo2_internals.h` 保留 Chromium 声明，客户端、线程池及内存分配器等保留 ISC 声明。mpv 的 `video/out/filter_kernels.c` 与 libplacebo 的 `src/filters.c` 均注明部分滤镜来自 Glumpy，附 [Glumpy BSD 许可](https://github.com/glumpy/glumpy/blob/master/LICENSE.txt)及两处上游署名。
- FFmpeg 的若干解码器、滤镜、格式和工具函数使用 BSD、MIT 或 ISC 条款。保留对应文件声明及 IJG 致谢。YumeCream 没有增删或修改上游的 `libavcodec/jfdctfst.c`、`jfdctint_template.c` 和 `jrevdct.c`。`libavutil/x86/x86inc.asm` 中的 x264 项目署名对应汇编宏文件，成品未链接 x264 编码器。
- Vulkan Loader 的 `loader/CMakeLists.txt` 第 67、68、82、83、97 行列入 cJSON、loader_json 和 Win32 目录实现。单独保留四份文件级 MIT、HPND 声明，包含头文件的不同署名。另保留两版 Vulkan-Headers 的 MIT 原文、SPIRV-Cross 的四份头文件声明及 Khronos 条款。
- glslang 上游 `LICENSE.txt` 中的 BSD 范例用占位说明概括了部分权利人。按 `glslang/` 和 `SPIRV/` 实际源码的四种 BSD 条款分组收录署名，并补入 `gl_types.h` 等头文件许可。NVIDIA 预处理器声明、Bison 例外等原文仍在 `licenses/native/msys2/glslang/LICENSE.txt`。

## 补充配方复核

0.2.18 另从 [MSYS2 UCRT64 仓库](https://repo.msys2.org/mingw/ucrt64/)读取下表各包开头的 64 KiB，解析其中完整的 `.BUILDINFO`，仅核对元数据。每项的 `pkgname`、`pkgver` 和 `pkgbuild_sha256sum` 都与 `CoreSources.zip` 中 `sources.json` 的包标识及 `top_level_sha256.PKGBUILD` 一致。此手工复核没有执行软件包，也没有验证这十个二进制包的完整哈希或签名。源包仍由 `Sources.py` 按锁定 SHA-256 整包核对。

复核时将表内标识放入文件名 `mingw-w64-ucrt-x86_64-<标识>-any.pkg.tar.zst`，保留版本中的 `~`。表内链接指向构建记录中列出的 MSYS2 作业。

| 包标识 | 上游构建 | PKGBUILD SHA-256 |
| --- | --- | --- |
| fast_float-8.3.2-1 | [38326519628](https://github.com/msys2/msys2-autobuild/actions/runs/38326519628/job/115066347071) | `99afc5f80f0f51f5b43196d546ed2db29a6d433f8b31947766927e22770a2927` |
| gcc-16.2.0-7 | [43451381757](https://github.com/msys2/msys2-autobuild/actions/runs/43451381757/job/131974158149) | `85344424bac9cbfb1da110d4c75989a69ff1a773d150b8ac8f339a9f2c41d0cc` |
| python-glad-2.0.8-3 | [21357237531](https://github.com/msys2/msys2-autobuild/actions/runs/21357237531) | `0ec4257f45282c5b5a955155a1259526e062e50200c671d209ff79675db2ff35` |
| rust-1.101.0-1 | [51683973416](https://github.com/msys2/msys2-autobuild/actions/runs/51683973416/job/159765931815) | `0ae6069af2565e58b289e138857a5a53ff142118d76f7414c57e3cf49e598f70` |
| spirv-headers-2~1.4.363.0-1 | [36933770749](https://github.com/msys2/msys2-autobuild/actions/runs/36933770749/job/110609100801) | `862b3692cef481ccb047c2d6ea34ce52c6889c54b93578448492d3606944c2bf` |
| spirv-headers-2~1.4.370.0-1 | [50404928868](https://github.com/msys2/msys2-autobuild/actions/runs/50404928868/job/155516549620) | `0a2e3c348327be37bd920ca9d82578fdc782b1792d2cd7159eda99ac49f88cdf` |
| spirv-tools-3~1.4.363.0-1 | [36933770749](https://github.com/msys2/msys2-autobuild/actions/runs/36933770749/job/110609100801) | `170dfa744d47093f6fd57697503417d2c7f85db5dd592c0c6394722165266b6e` |
| vulkan-headers-1~1.4.363.0-1 | [36933770749](https://github.com/msys2/msys2-autobuild/actions/runs/36933770749/job/110609100801) | `c5de488dc1b545603c5eba28f8f117f8a7743070d2f0d69a585e7a85d739a256` |
| vulkan-headers-1~1.4.370.0-1 | [50404928868](https://github.com/msys2/msys2-autobuild/actions/runs/50404928868/job/155516549620) | `2332648a896b32878fd77479a660f833eab1ebf3bd600ec82591139cdda08a91` |
| xxhash-0.8.4-1 | [35454582828](https://github.com/msys2/msys2-autobuild/actions/runs/35454582828/job/105927515629) | `1bd645d6e77b822351daea3c0bf24b19b71835559f6e9539ef7f1dba748abb4c` |

## GCC 与 shaderc

随包的 libgcc、libstdc++ 均来自 [GCC 16.2.0-9](https://repo.msys2.org/mingw/sources/mingw-w64-gcc-16.2.0-9.src.tar.zst)。两份构建记录对应的 PKGBUILD SHA-256 为 `14976d9a87ffd9edb7f0cf34c9c0de17d280ffa987422b2a055a8c8eb4b15f3b`。两个运行库许可目录分别需有 `COPYING3` 和 `COPYING.RUNTIME`。

按 [GCC Runtime Library Exception 3.1](https://gcc.gnu.org/onlinedocs/libstdc++/manual/license.html)，例外是 GPLv3 第 7 条下的额外许可。它只适用于带相应声明的文件，且有独立模块、合格编译过程等条件。YumeCream 按 GPLv3 提供整体及对应源码，保留例外原文，无需借该例外把整体改按其他条款发布。下游若另行依赖例外，需核实处理 GCC 中间表示的软件与插件等条件。原始构建记录中的 `options = !lto` 只说明包管理器中关闭了该选项。

libplacebo 的导入表包含两个 GCC 运行库、libdovi、shaderc、SPIRV-Cross 和 Vulkan Loader。对 `libshaderc_shared.dll` 的核对分三步。

1. [shaderc 2026.5-1](https://repo.msys2.org/mingw/sources/mingw-w64-shaderc-2026.5-1.src.tar.zst) 的 PKGBUILD 对应提交的补丁调整了 glslang 和 SPIRV-Tools 的链接顺序，移除内置第三方子目录。包名、`.BUILDINFO` 和源码归档指向 2026.5，包内 `shaderc.pc` 仍写 2026.4.1。以配方哈希及源码输入为准。
2. [共享库目标](https://github.com/google/shaderc/blob/v2026.5/libshaderc/CMakeLists.txt)第 34–35 行调用 `shaderc_default_compile_options`。[编译选项](https://github.com/google/shaderc/blob/v2026.5/cmake/utils.cmake)第 60–71 行在非 MSVC 的 Windows 构建且未启用共享 CRT 时设置 `-static -static-libgcc -static-libstdc++`，配方未打开该开关。DLL 的普通和延迟导入仅列 Windows 系统接口，内部可见 `GLIBCXX_TUNABLES`、`glibcxx.eh_pool`、`pthreads/src/rwlock.c`、`glslang Khronos. 16.7.0` 及 `spvtools` 字符串。因而将这些静态依赖的源码和声明一并纳入。
3. DLL 内 GCC 16.2.0 的 Rev7 与 Rev4 标识分别出现 212 和 196 次。[shaderc 与 glslang 构建记录](https://github.com/msys2/msys2-autobuild/actions/runs/47872030889/job/146813793896)所列 GCC 为 16.2.0-7，[SPIRV-Tools 1.4.363.0 的构建记录](https://github.com/msys2/msys2-autobuild/actions/runs/36933770749/job/110609100801)所列 GCC 为 16.2.0-4。这与不同批次编译的对象一起链接相符。编译器标识本身不能定位静态库的每个成员。随包保留链接环境的 [GCC 16.2.0-7](https://repo.msys2.org/mingw/sources/mingw-w64-gcc-16.2.0-7.src.tar.zst) 和动态运行库的 16.2.0-9 两份配方。两者的 `gcc-16.2.0.tar.xz` 哈希同为 `e6738e29597f733270731aa90600f37ffdc045079dfc27ec7e8192cc81085c3e`。

shaderc 的构建环境使用 glslang 16.7.0-1、SPIRV-Tools 和 SPIRV-Headers 1.4.363.0-1。不要用其他组件涉及的 1.4.370.0-1 覆盖。保留 glslang 多方版权、[补充声明](notices/libplacebo-shaderc-NOTICES.txt)中的 SPIRV-Headers、xxHash、fast_float、glad，以及 Vulkan 头文件对应版本。[Apache 2.0 组件可纳入 GPLv3 项目](https://www.apache.org/licenses/GPL-compatibility.html)。按 [Apache 2.0 第 4 条](https://www.apache.org/licenses/LICENSE-2.0)保留许可副本、修改标记和适用的 NOTICE 内容。

## libdovi 与 Rust

[libdovi 3.5.0-1](https://repo.msys2.org/mingw/sources/mingw-w64-libdovi-3.5.0-1.src.tar.zst) 的构建记录含 cargo-c 0.10.28-1 和 [Rust 1.101.0-1](https://repo.msys2.org/mingw/sources/mingw-w64-rust-1.101.0-1.src.tar.zst)。锁定配方使用 `cargo cbuild --release --frozen --all-features`，项目设置 `-Cpanic=abort`。按原始文件复核得出以下结果。

- 从 [dolby_vision/Cargo.lock](https://github.com/quietvoid/dovi_tool/blob/libdovi-3.5.0/dolby_vision/Cargo.lock) 的主包递归遍历，排除 Cargo.toml 中仅供开发使用的 criterion 分支，得到 29 个 crate。另有 9 份不同版本或额外的标准库依赖。逐个核对 [38 个归档](notices/libdovi-RUST-NOTICES.txt)的 SHA-256，均与相应锁文件的 `checksum` 相符。部分过程宏只在构建时使用。
- [标准库 Cargo.lock](https://github.com/rust-lang/rust/blob/1.101.0/library/Cargo.lock) 的 31 项外部源均在 `library/vendor/` 下有相应目录、Cargo.toml 和匹配的 `.cargo-checksum.json` 包哈希。这包括其他目标平台及测试依赖。Windows 使用的 `windows-link` 从同一源树的 `library/windows_link` 按路径引入。
- `libdovi.dll` 中找到 14 个带版本号的 crate 源码路径标记，以及 `library` 下的 alloc、core、std、panic_abort 路径。该结果可与锁文件交叉核对。未发现路径的组件仍可能参与链接。
- [Rust REUSE.toml](https://github.com/rust-lang/rust/blob/1.101.0/REUSE.toml) 对 `library/core/src/unicode/unicode_data.rs` 单列 Unicode-3.0、1991–2024 年署名，对 `library/std/src/sync/mpmc` 单列 Crossbeam 2019 年署名。两项见[内核文件级声明](../../licenses/native-extra-NOTICES.txt)。原有 unicode-ident 1991–2023 年声明继续保留。

[Rust core](https://github.com/rust-lang/rust/blob/1.101.0/library/core/src/lib.rs) 通过路径直接纳入 core_arch 和 core_simd，二者有独立的 MIT 版权声明。[compiler-builtins](https://github.com/rust-lang/rust/blob/1.101.0/library/compiler-builtins/compiler-builtins/Cargo.toml) 还涉及 LLVM 例外及多项条款。除 Rust 根许可及补充声明外，按同一 Rust 源包保留以下文件。收录 libm 声明是保守处理，不能据此推断具体数学函数已进入 DLL。

| 原始文件 | 随应用分发的副本 |
| --- | --- |
| [core_arch/LICENSE-MIT](https://github.com/rust-lang/rust/blob/1.101.0/library/stdarch/crates/core_arch/LICENSE-MIT) | [rust-core-arch-MIT.txt](../../licenses/rust-core-arch-MIT.txt) |
| [core_simd/LICENSE-MIT](https://github.com/rust-lang/rust/blob/1.101.0/library/portable-simd/crates/core_simd/LICENSE-MIT) | [rust-core-simd-MIT.txt](../../licenses/rust-core-simd-MIT.txt) |
| [libm/LICENSE.txt](https://github.com/rust-lang/rust/blob/1.101.0/library/compiler-builtins/libm/LICENSE.txt) | [rust-libm.txt](../../licenses/rust-libm.txt) |

## 修改库后重新构建

应用从程序集内的清单核对 DLL 哈希。只替换成品目录的 DLL 或相邻 JSON 会触发完整性检查。按 [LGPL 2.1 第 6(a)、6(d) 条](https://opensource.org/license/lgpl-2-1)，随成品提供应用和库的源码、构建脚本及修改后重建途径，保留为调试修改而进行逆向工程的权利。此处不依赖直接替换成品 DLL 的方案。

1. 解压同版应用源码与内核源码，按[构建说明](README.md)建立独立内核目录。用对应源包的配方和补丁编译要修改的库，将自己构建的兼容 DLL 放进新目录的 `bin`。仅使用自己审查过的代码。在应用源码根目录运行下例，假设新目录为 `artifacts/modified-core`，且沿用原有 DLL 文件名及依赖关系。

   ```powershell
   $core = (Resolve-Path -LiteralPath artifacts/modified-core).Path
   $manifest = Join-Path $core 'manifest.json'
   $data = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json -AsHashtable
   foreach ($name in @($data.files.Keys)) {
       $dll = Join-Path $core "bin/$name"
       $data.files[$name] = (Get-FileHash -LiteralPath $dll -Algorithm SHA256 -ErrorAction Stop).Hash.ToLowerInvariant()
   }
   $data | ConvertTo-Json -Depth 32 | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
   dotnet publish src/AnimeDesk.csproj -c Release -r win-x64 --self-contained false "-p:NativeCoreDir=$core" -o artifacts/modified-app
   ```

2. [应用项目](../../src/AnimeDesk.csproj)将新清单嵌入 `YumeCream.PlaybackManifest`。示例用于本机重建。若接口、文件名或依赖有变，需一并调整调用方、导入清单和依赖集合。再分发时保留修改说明，更新相应配方、来源、许可、锁定清单及源码包，重新验证两个成品。

## 交付条件和本轮核验范围

- 按 [GPLv3 第 1、4–6 条](https://gcc.gnu.org/onlinedocs/libstdc++/manual/appendix_gpl.html)，网络发布时在同一下载位置提供可修改的同版应用、内核和数据库源码，包括必要的补丁、接口、构建及安装脚本，保证同等获取途径且不另收费。保留许可、署名、修改记录和无担保说明。短期 CI 缓存不能承担长期供应。
- 本轮核对了 35 个本地 DLL 与内核源码包内清单的哈希、运行包及补充配方、Rust 锁文件与上述源码声明。MSBuild 求值列出 35 个内容项和嵌入清单。清单 `windows` 中的 39 个导入名称由目标 Windows 系统提供，包含 [API 集](https://learn.microsoft.com/en-us/windows/win32/apiindex/windows-apisets)及 [UCRT](https://learn.microsoft.com/en-us/cpp/windows/universal-crt-deployment) 接口。按系统库范围处理这些由操作系统自带、用于访问其功能的接口。随包提供的 Vulkan Loader、MinGW 运行库均已纳入源码范围。
- 现有材料没有上游逐对象链接映射、完整编译插件日志或全部第三方 DLL 的逐字节重建证明。可在升级依赖时增加本地重编、链接映射和目标平台 Cargo 特性树，进一步验证静态成员。缺少这几类审计辅助记录本身不构成 GPLv3 禁发条件。若发现缺少实际构建所需的源码、补丁或适用的声明，须补足后再分发。
- 导入表无法穷举运行时按需加载的驱动与组件。更换安装器、运行库或内核后，重新核对成品中实际附带的文件。上述工程核验不涵盖目标地区的编解码专利或商标授权。
