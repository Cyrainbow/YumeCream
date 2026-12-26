# YumeCream · Windows x64 打包说明

在项目根目录运行 PowerShell 7。常规发布请使用 [build/Release.ps1](../build/Release.ps1)，脚本为每轮创建单独的编译和发布目录。默认先生成干净的 win-x64 自包含发布目录，再在其中加入用户说明和与实际构建对应的许可证、组件清单及源码获取说明。请勿把个人媒体库、测试数据或私有证书放进目录。

图标以 [A4 原稿](../src/Art/README.md) 为准。打包时自动生成向导位图并验证多尺寸图标。NSIS 在封装卸载程序前运行 IconChecks.ps1，安装包生成后再检查主程序及安装器，无需在开发机安装或卸载产品。任一档原生图标不符均停止打包。

## 准备打包工具

使用 [NSIS 官方发布目录](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/) 中的 3.13 压缩包。工具无需安装，只解压至工作区。已有本地工具时跳过此步骤。

```powershell
./build/PrepareNsis.ps1
```

## 本地打包与核对

从项目根目录执行。先按照[开发说明](../DEVELOPMENT.md)准备 .NET 10 SDK、Python 环境和 7-Zip。运行播放验证还需能编码 H.264、HEVC、AV1 和 AAC 的 ffmpeg.exe。以下示例使用版本 0.2.11，换版时同步修改输出目录。

```powershell
./build/get-mpv.ps1 -CoreDir artifacts/local-core
./build/Release.ps1 -CoreDir artifacts/local-core -OutputDir artifacts/Release-0.2.11
./tests/NativeCore/VerifyPackages.ps1 -PackageDir artifacts/Release-0.2.11 -Gpu
```

1. `get-mpv.ps1` 调用 Python 自编 FFmpeg 和 libmpv。默认内核目录为 `artifacts/local-core`。已有对应内核可跳过第一行。要从缓存重新编译，指定新目录并加 `-Offline`，打包和验证都通过 `-CoreDir` 指向该目录。
2. `Release.ps1` 准备并核对[MiSans 字体](../src/Fonts/README.md)，在独立路径还原锁定依赖、发布自包含程序，再加入自编内核、使用说明和许可材料。默认使用工作区中的 NSIS，也可传入 `-MakeNsis` 指向 makensis.exe。成品为 `YumeCream-0.2.11-Setup.exe` 和 `YumeCream-0.2.11-Portable.zip`。
3. `VerifyPackages.ps1` 用 7-Zip 检查归档，将两份程序解到 `.work/verify-*`，逐文件比较 SHA-256，并检查便携标记、运行时、内核文件和内嵌字体。随后从各自目录载入 libmpv 运行解码测试。`-Gpu` 增加隐藏窗口 D3D11 播放验证。这里没有运行安装程序或改动安装注册信息。

## 本机字体和运行时构建

Lean 构建不运行字体下载脚本，不打包字体或 .NET 桌面运行时。使用与默认版相同的播放器和数据库，运行前安装 .NET 10 Desktop Runtime x64。不要将两个版本解压到同一位置。从自包含安装版切换至 Lean 安装版前，请备份资料并卸载旧安装版，避免旧运行时文件残留。

~~~powershell
./build/Release.ps1 -Lean -OutputDir artifacts/Lean
./tests/NativeCore/VerifyPackages.ps1 -Lean -Gpu -PackageDir artifacts/Lean
./build/PrepareAssets.ps1 -Lean -OutputDir artifacts/Lean -CoreSources artifacts/core-sources/YumeCream-0.2.11-CoreSources.zip -DatabaseSources artifacts/deps/YumeCream-0.2.11-DatabaseSources.zip
~~~

最后一行需先按下文准备数据库源码包，并准备与本版对应的[内核源码包](../build/native/README.md#生成内核源码包)。生成的安装程序和便携压缩包名称中带有 `-Lean-`，应用、数据库及内核源码包由两种构建共用。校验文件须与本次实际成品匹配，不能从另一版本复制。

## 核对与升级

单独复核发布目录时，使用 `./packaging/pack.ps1 -PublishDir <发布目录> -CoreDir artifacts/local-core -ValidateOnly`，将占位符替换为 Release.ps1 输出的 `artifacts/publish-*` 目录。此模式只检查目录，无需 NSIS。检查依据包括 `YumeCream.deps.json`、内核清单、许可材料和字体哈希。打包时跳过调试符号，拒绝额外文件、链接和未认可目录。

## 编制源码包与校验清单

`./packaging/source.ps1 -OutputDir artifacts/Release-0.2.11` 生成 `YumeCream-0.2.11-Source.zip`。项目源码按文件白名单收录，排除内部评审、日志、字体二进制和用户档案，界面截图仅含已审核的演示画面。另按[内核源码包说明](../build/native/README.md#生成内核源码包)生成 `YumeCream-0.2.11-CoreSources.zip`。再用下列命令准备[数据库对应材料](../build/database/README.md)。核对三份源码与本轮构建所用版本。

~~~powershell
python -B build/database/Sources.py --version 0.2.11 --output artifacts/deps
~~~

工作区干净且当前提交与本地标签 `v0.2.11` 一致时，可在本地重建一套私有草稿材料。

```powershell
./build/New-PrivateDraft.ps1 -CoreDir artifacts/local-core -CoreSources artifacts/Release-0.2.11/YumeCream-0.2.11-CoreSources.zip -DatabaseSources artifacts/deps/YumeCream-0.2.11-DatabaseSources.zip
```

该命令在独立的 `artifacts/draft-*` 目录准备五个成品和 `SHA256SUMS.txt`。使用该目录重新执行成品验证。默认只生成本地文件，上传与对外分发须单独确认。另见[私有发行草稿](../DEVELOPMENT.md#私有发行草稿)和[许可检查](../LICENSE-AUDIT.md)。

## 0.2.5 起的安装和升级

- **首次安装**　程序位于当前用户的 %LOCALAPPDATA%\Programs\YumeCream，新建资料库位于 %LOCALAPPDATA%\YumeCream。默认创建开始菜单入口，桌面快捷方式可选。
- **从旧安装版升级**　先备份个人资料并退出应用及托盘。已注册的旧版沿用 %LOCALAPPDATA%\Programs\AnimeDesk 程序目录，启动文件改为 YumeCream.exe。已有旧资料库继续从 %LOCALAPPDATA%\AnimeDesk 读取。沿用旧版内部卸载键以保持单个应用条目，系统显示名更新为 YumeCream。安装与卸载会检查两个档案目录的运行锁，均保留个人资料。
- **快捷方式和自启动**　保留同名用户文件。更换快捷方式前核对安装器记录的写入时间和启动目标，确认新入口已创建后才移除旧入口。桌面原有的安装器快捷方式会自动勾选更新。仅当旧自启动命令与当前安装的旧版路径完全匹配、且新键无冲突时才迁移。卸载保留用户自行修改的入口。
- **程序目录**　升级先解包到同盘临时目录，再替换程序目录。仅按文件清单移除已替换的旧程序组件。程序目录请勿存放其他文件。
- **便携版**　ZIP 包含 YumeCream 子目录和 portable.flag 标记，不附带 Data 目录。解压到本地可写的非同步路径。升级时先备份，彻底退出软件，解压新版本至新目录，再复制旧 Data 或从完整备份还原。请勿手动将两个版本的程序目录拼接。
- 打包脚本只生成文件，不运行安装程序、不自动发布。产物默认未签名。安装、重复升级、卸载、低磁盘空间和标准账户测试需要在隔离 Windows 环境完成。压缩文件校验不能替代这些实测。
