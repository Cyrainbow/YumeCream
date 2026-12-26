# 自编 Windows x64 播放内核

Public 不捆绑播放库。Personal 自用版、内部 Lean 版和独立测试版共用自编 FFmpeg、libmpv 及锁定的 MSYS2 UCRT64 运行库。Personal 自用版自带 .NET 10 桌面运行时。Lean 和下文的独立测试版使用本机 .NET 10 Desktop Runtime x64。

## 编译与打包

在项目根目录使用 PowerShell 7。准备 Windows x64、Python 3.12、curl.exe 和 Python 的 zstandard、pefile 包。实测版本为 zstandard 0.25.0、pefile 2024.8.26。构建应用还需 .NET 10 SDK，打包和验证工具见[打包说明](../../packaging/README.md)。

```powershell
./build/get-mpv.ps1 -CoreDir artifacts/local-core
./build/Release.ps1 -Personal -CoreDir artifacts/local-core -OutputDir artifacts/Release-0.2.12
./tests/NativeCore/VerifyPackages.ps1 -PackageDir artifacts/Release-0.2.12 -Gpu
```

第一行调用 `python -B build/native/core.py --output artifacts/local-core`，可省略默认的 `-CoreDir`。首次编译下载锁定的上游源码、Meson、MSYS2 工具链和运行库，核对 SHA-256 后解包。编译器只在临时环境使用。输出包括 `bin/`、`licenses/` 和 `manifest.json`。后续构建可直接复用该目录。重编时选用新目录，并向打包和成品验证脚本传入相同的 `-CoreDir`。

默认在系统临时目录建立独立工作区，输出实际路径并保留日志。Windows 短路径不可用时可直接运行 Python 命令，追加 `--temp D:/build-temp` 指向已有且无空格的英文目录。用 `--jobs 6` 限制并发。缓存位于 `.work/oss`，齐备后可给 PowerShell 包装脚本传入 `-Offline` 或给 Python 脚本追加 `--offline`。应用还原、字体、附加源包各有自己的缓存。

第二行准备[MiSans 字体](../../src/Fonts/README.md)，将三个原版字重嵌入应用，随包提供协议。打包时核对锁定来源、编译选项、DLL 依赖与校验值、第三方声明。第三行解包比对两个成品，分别运行播放测试。需要可生成测试片的 ffmpeg.exe，支持 libx264、libx265、libaom 和 AAC。测试生成器用到的外部视频编码器不随产品提供。

## 可选的独立测试版

```powershell
./build/native/Candidate.ps1 -CoreDir artifacts/local-core -OutputDir artifacts/local-check
./tests/NativeCore/Run.ps1 -Gpu -Dll artifacts/local-check/libmpv-2.dll
```

选择新的输出目录。测试版使用独立的 Data 目录，默认内嵌 MiSans。测试系统字体时可追加 `-EmbedMiSans:$false`。解码检查默认静音、空输出，`-Gpu` 另以隐藏窗口测试 D3D11。传入 `-Dll` 路径数组可用同一组自制测试片比较多个内核。

## 生成内核源码包

`Sources.py` 读取本轮的内核清单与原始源码归档。默认布局下，使用以下命令在临时目录整理输入。若已有包含 `core/manifest.json` 和 `sources/` 的构建目录，可直接将该目录传给 `--build`。

```powershell
$inputs = Join-Path $PWD ('.work/native-inputs-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$inputs/core","$inputs/sources" -Force | Out-Null
Copy-Item -LiteralPath artifacts/local-core/manifest.json -Destination "$inputs/core"
Copy-Item -LiteralPath .work/oss/ffmpeg.tar.gz,.work/oss/mpv.tar.gz,.work/oss/meson.tar.gz -Destination "$inputs/sources"
python -B build/native/Sources.py --build $inputs --version 0.2.12 --output artifacts/Release-0.2.12
```

使用自定义内核目录时替换清单路径。原始 MSYS2 二进制包默认从 `.work/oss/archives` 读取，可传入 `--archives` 指定。脚本核对二进制哈希、DLL 和构建记录中 PKGBUILD 的 SHA-256。首次运行会获取官方 MSYS2 源包和 Rust 依赖，默认缓存于 `.work/yc-release-deps/cache`。缓存齐备可追加 `--offline`。输出文件为 `YumeCream-0.2.12-CoreSources.zip`，可作为 `New-PrivateDraft.ps1` 的 `-CoreSources` 参数。项目源码另行通过 `packaging/source.ps1` 生成。

## 核对源码材料

`python -B build/native/Sources.py --verify-index 路径/内核源码包.zip --version 0.2.12` 比对上游归档、MSYS2 源包和 Rust crate 清单与仓库锁定值。`build/PrepareAssets.ps1` 还会检查实际归档条目、哈希、构建脚本和便携包内核。仅核对归档自带的校验文本不足以发现同时被替换的清单和内容。

本轮收录 29 份运行包配方和 10 份补充配方。libdovi 所用 Rust 1.101.0-1 的归档含标准库及 MSYS2 补丁。shaderc 构建环境的 GCC 16.2.0-7 与随包运行库所用的 GCC 16.2.0-9 分开收录。归档以实际构建记录为准，不能用同名的新版本替代。

## 构建范围与复查

FFmpeg 保留本地文件解码、D3D11VA、DXVA2、dav1d 和截图所需编码功能，关闭自动探测、网络协议和外部视频编码器，未启用 nonfree。libmpv 使用 D3D11、WASAPI、libass 和 libplacebo。应用的 Bangumi 请求继续经 .NET 处理。内核不支持光盘或网络串流。变更后应回归外挂字幕、音轨、编码识别、时轴预览、截图和休眠恢复。

`lock.json` 记录上游归档及工具链版本，`payload.json` 列出交付组件和固定哈希。成品中的 `licenses/native-manifest.json` 记录实际 FFmpeg 配置、PE 依赖图、DLL 哈希和 MSYS2 来源，`licenses/native/` 含上游条款及补充声明。

核对内核源码包中的 README.txt 和 sources.json，区分实际运行包与构建时依赖。动态导入表无法穷举静态和运行时加载组件。对外分发前仍需复查传递依赖、补丁、安装构建脚本、系统库、素材、专利与第三方声明。详见[项目许可审查](../../LICENSE-AUDIT.md)。
