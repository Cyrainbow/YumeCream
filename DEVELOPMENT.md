# 项目维护与构建

项目当前版本为 0.2.18。早期项目文件名和命名空间保留 AnimeDesk。参阅[用户手册](USAGE.md)、[版本记录](CHANGELOG.md)、[维护说明](CONTRIBUTING.md)及[许可核查](LICENSE-AUDIT.md)。

## 首次协作与自动验证

从当前仓库进行完整克隆。初始标签为 `v0.2.10`，唯一根提交是 `63c42095092f089e36394f3e4b60aaeb74701346`。不要将旧仓库设为新远端、批量推送引用或重写初始标签。移植修复时请审阅差异，避免引入旧的父提交。

### 第一次运行

在 Windows x64 上准备 Git、Python 3.12 x64（含 pip）、PowerShell 7 x64、.NET SDK 10 x64（自动测试使用 10.0.405）及 .NET 10 桌面运行时。确保能从命令行运行 `python.exe`、`git.exe` 和 `curl.exe`。无需预装 Visual Studio、MiSans 或系统播放器。

在 PowerShell 7 中完整克隆项目，第一次联网构建并启动开发副本。

~~~powershell
git clone https://github.com/Cyrainbow/YumeCream.git
Set-Location YumeCream
./build/StartDev.ps1 -InstallGuard
~~~

脚本会核对历史和许可、下载并校验思源黑体，在项目目录准备锁定的 Python 构建依赖和播放库，按锁文件还原 NuGet 包，编译并校验应用。首次编译耗时较长。已核验的播放库会复用，校验失败时先排查文件来源。不要复制旧发行目录中的 DLL。

日常修改后先退出开发副本，再执行 `./build/StartDev.ps1`。只构建加 `-NoLaunch`。缓存齐备后可用 `-Offline` 离线构建，此参数不改变应用内的网络设置。开发副本包含验证入口，仅用于调试，片库在 `.work/dev/app/Data`，可选字体在 `.work/dev/app/verification-local`，请保留同目录的 `portable.flag`。这些目录不会进入版本库。

### 推送与自动验证

请先在 [GitHub 邮箱设置](https://github.com/settings/emails) 复制自己账号的 `noreply` 地址，再用 `git config --local user.email "替换成该地址"` 配置当前克隆。避免使用真实邮箱。在[协作指南](CONTRIBUTING.md)查看分支和审核流程。

以下命令可分别用于更新检查脚本、运行测试和比对当前已提交源码。请先运行上述开发脚本准备依赖。

~~~powershell
./build/EnableSourceGuard.ps1
./build/CheckWindows.ps1
./packaging/source.ps1 -OutputDir artifacts/source-check
./build/SourceDraft.ps1 -Directory artifacts/source-check
~~~

- 第一条命令只为本地仓库安装推送前检查。它检查历史起点、提交邮箱、提交说明、文件类型、二进制资源和部分敏感信息。仓库移动或检查脚本升级后请重新安装。已有自定义钩子时须手动整合。其他克隆和跳过钩子的推送不受保护，请在推送前自行查看暂存差异和目标引用。云端检查发生在推送后。
- 指向 `main` 的合并请求和合并后的主线提交都会触发 [Windows 工作流](.github/workflows/windows.yml)。它检查第三方声明、片库、离线资料、播放组件校验、备份恢复及导出，从锁定源码编译 mpv 和 FFmpeg，生成安装包和便携包，并逐文件核对源码包和提交。必需检查名称是 `Windows build, offline tests and source integrity`，如需改名请同步更新仓库的主分支规则。
- 合并前解包比较安装版和便携版，不运行安装程序。合并后在临时 Windows 主机上实际安装、重装、比对便携包、验证旧组件保护并卸载，检查测试资料是否保留。公开仓库的工作流不会上传成品或发布版本。

## 代码地图

| 目录或文件 | 职责 |
|---|---|
| src/AnimeDesk.csproj、App.xaml、App.xaml.cs | Windows x64 WPF 入口、主题模板、数据根目录、单实例锁 |
| src/Shell.cs、Ui.cs、Pages.cs、Collection.cs | 导航、背景、首页、详情、剧集、收藏、筛选、观看历史与统计 |
| src/Design.cs、SoftBorder.cs、WindowFrame.cs、DialogFrame.cs | 字体、控件与外窗连续曲线、窗口缩放、任务栏边界、弹窗框架 |
| src/SharpText.cs、TextRaster.cs | 非编辑文字的原生排版、分级轮廓采样、按 DPI 更新和字形覆盖率缓存 |
| src/Fonts | 内置思源黑体、可选的 MiSans 导入与校验，源码压缩包不含字体二进制文件，来源与校验见[字体说明](src/Fonts/README.md) |
| src/Actions.cs、Media.cs、Preferences.cs | 档案与图片编辑、导入监控、播放事件接入、备份与设置 |
| src/Library | 文件识别、分组、路径迁移、搜索、有效观看时段、SQLite 与 ZIP 校验、导出 |
| src/Playback | libmpv 原生调用、视频子窗口和独立悬浮控件、字幕音轨、输入与预览 |
| src/Metadata | 公开资料请求、请求取消、缓存、匹配、手改字段优先、发现与日历 |
| src/Models.cs、RestoreSafety.cs | 跨模块共享模型、恢复时重置网络和提醒授权 |
| src/Art | 应用图标。纯色首页无需插画 |
| tests | 片库、播放、联网和主程序独立验证入口 |
| packaging、build | NSIS、便携包、自编播放内核与源码校验、图标生成、构建入口 |

## 本地构建

安装包和便携包共用一个应用和同一套自编播放库。两者都依赖 .NET 10 桌面运行时 x64，构建不需要 MiSans。`CheckWindows.ps1` 和 `Release.ps1` 会从 Adobe 仓库获取并核验思源黑体，离线构建请事先按[字体说明](src/Fonts/README.md)准备。

在 Windows x64 下准备 .NET 10 SDK、PowerShell 7、Python 3.12、zstandard、pefile 和 curl.exe。打包和验证还需要 NSIS 3.13、7-Zip，以及可用 libx264、libx265、libaom 和 AAC 生成测试视频的 ffmpeg.exe。项目可使用本地的 `.tools/dotnet` 和 `.tools/nsis`。项目源码 ZIP 不含这些工具、编译后的依赖和 NuGet 缓存。

在项目根目录使用 PowerShell 7。首次构建需要联网取得上游源码、MSYS2 软件包和 NuGet 依赖。以下环境变量仅在本次进程有效。

~~~powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_NOLOGO='1'
$env:DOTNET_CLI_HOME=Join-Path $PWD '.work'
$env:NUGET_PACKAGES=Join-Path $PWD '.work/packages'
$dotnet=if(Test-Path .tools/dotnet/dotnet.exe){(Resolve-Path .tools/dotnet/dotnet.exe).Path}else{(Get-Command dotnet.exe).Source}
$env:DOTNET_ROOT=Split-Path -Parent $dotnet
./build/get-mpv.ps1  # 已有完整的 artifacts/local-core 时跳过
./build/PrepareFonts.ps1
& $dotnet restore src/AnimeDesk.csproj --locked-mode --packages .work/packages
& $dotnet build src/AnimeDesk.csproj -c Release --no-restore
~~~

`get-mpv.ps1` 调用 `build/native/core.py`，默认在 `artifacts/local-core` 生成内核、清单和许可材料。已有核验过的内核时可跳过此步。重编时应选新目录，缓存齐备可加 `-Offline`。如自定义目录，在直接调用 `dotnet build` 时以 `-p:NativeCoreDir=绝对路径` 指明同一目录，正式打包则用 `-CoreDir`。详见[内核构建说明](build/native/README.md)和[第三方声明](THIRD-PARTY.md)。

应用图标可以用 pwsh -STA -File build/icon.ps1 重建。见 [A4 原稿与图标生成](src/Art/README.md)。

运行未放置 portable.flag 的普通构建将使用安装版数据目录。调试和回归请优先使用独立目录内的便携副本或以下测试入口。

## 运行验证

- 请用隔离桌面做自动化检查。双屏环境需手动重启时可用 `YumeCream.exe --quiet-left`，让主窗在最左侧工作区居中且不主动抢焦点。平时双击仍按用户的窗口记忆设置启动。
- 旧库附加内容整理在 `Library/BonusRepair.cs` 中，只处理同一批次且来源明确的旧条目。数据库事务前先做完整备份，失败时重新加载旧库。恢复整理前的这份备份后，不会在下次启动时重复整理。


~~~powershell
& $dotnet run --project tests/FontRetry -c Release
& $dotnet run --project tests/LibraryChecks -c Release
& $dotnet run --project tests/MetadataChecks -c Release
& $dotnet run --project tests/Playback -c Release -- --subtitles
$media = & ./tests/Playback/samples.ps1
& $dotnet run --project tests/Playback -c Release -- $media
$long = & ./tests/Playback/samples.ps1 -Long
& $dotnet run --project tests/Playback -c Release -- --long $long (Join-Path $PWD '.work/long-video')
$hdr = & ./tests/Playback/samples.ps1 -HdrLong
& $dotnet run --project tests/Playback -c Release -- --av $hdr (Join-Path $PWD '.work/av') 360
& ./tests/NativeCore/BundledPlayback.ps1 -Keep
& ./tests/RunShellChecks.ps1 -Keep
& ./tests/RunShellChecks.ps1 -DialogsOnly -Keep
& ./tests/RunShellChecks.ps1 -PerformanceOnly -Keep
& ./tests/RunDpiChecks.ps1 -Keep
& ./tests/RunScaleChecks.ps1
~~~

`--subtitles` 在临时目录创建字幕命名样例，测试季集匹配、语言排序和多部作品混放，不加载播放组件。`BundledPlayback.ps1` 在独立目录中用同一套内核构建带测试入口的程序，启动两个进程。同一套字幕用例通过后，用合成视频验证导入、四条字幕的优先级与手选记忆、原分辨率带字和无字 PNG 的像素差异、SQLite 续播和自动连播。可传 `-CoreDir` 指向刚编译的播放库。正式程序不编入测试入口。

`--av` 在真实桌面上检查 90 分钟 HEVC Main10 样片的 BT.2020/PQ 信息、跨屏控件边界、长距离跳转和指定秒数内的音画时钟。播放窗口会短暂移到各显示器。默认使用空音频输出。换成 `--av-device` 可通过 Windows WASAPI 播放无声轨，测试播放器本身也会静音。两种测试都无法据此判断扬声器实际延迟、显示器峰值亮度或整片连续播放的表现。

对已解压的便携版，可将程序目录传给独立启动检查，例如 `python -X utf8 tests/StartupChecks.py artifacts/portable-check/YumeCream --expect-animation`。此项测试另需 Windows Python、Pillow 和 NumPy，正式程序不依赖 Python。可追加 `--theme 深灰`、`--startup-page 番剧库` 或 `--maximized`。关闭了系统动画时省略 `--expect-animation`。仅复制程序组件到临时私有桌面，逐帧记录 PrintWindow 结果，窗口坐标和采样 JSON 留在 `.work/startup-tests`。不能据此推断采样间隔内的全部显示帧。

主程序回归从本地包缓存离线构建隔离副本，启动四次，生成测试图、静音音轨、临时数据库与证据。第一轮检查 34 个页面状态、按下与松开反馈和四档 DPI，第三次故意绕过窗口退出保存，第四次验证恢复。另用 -DialogsOnly 启动隔离副本，检查 38 个弹窗场景和安全默认键。正式发布不编译测试入口。省略 -Keep 时自动清理本轮成功的主程序临时目录。播放测试的图像和日志由测试程序保留在其提示的临时目录中。

-PerformanceOnly 用 250 季、3000 个模拟文件条目测试启动、内存和页面切换。RunDpiChecks.ps1 在三个独立进程内以 96、120、144 DPI 对窗口内容和播放器控件进行离屏排版，检查绘制字形、控件可见区域和越界。使用 -Keep 保留截图及日志。

RunScaleChecks.ps1 分别为 100、1,000、5,000、10,000 个模拟季度启动建库与重读进程，按每季 12 集生成记录。测试归并、保存、搜索及离屏布局，1,000 季另用隐藏窗口测试滚动、返回、收藏、展开历史和加载 100 张本地测试 JPEG。在已配置原始字体的旧版源码根目录上可传入 -SourceRoot 对比基础项目。每次使用独立临时目录，按需指定 -OutputRoot。

[备份恢复专项](tests/BackupChecks/README.md) 单独测试强制结束、锁定和空间不足，以及旧版档案恢复。只在测试副本中运行。协作分工和任务状态见[协作指南](CONTRIBUTING.md)。

需要重新核对真实公开数据时，运行下列可选联网测试。它使用测试片名与公开编号，先验证无效代理不会回退，另外可测试已有回环代理与直连。不会自动启动代理或改写系统配置。API 内容随时间变化，应重新判断失败断言是接口变化还是程序回归。

~~~powershell
& $dotnet run --project tests/MetadataChecks -c Release -- --live --custom --direct
~~~

## 构建和验证正式包

选择新的输出目录，按[打包说明](packaging/README.md)生成、核对安装包和便携包以及对应的三份源码。完整的源码校验需要保留项目历史的干净克隆。只有源码包时仍可构建和验证程序。`Release.ps1` 从项目读取版本号，支持用 `-MakeNsis` 指向 makensis.exe。

需要测试交互窗口时，在隔离桌面上执行 `./tests/WindowChecks.ps1 -AppDir ./src/bin/Release/net10.0-windows/win-x64`。请先完成上面的普通 Release 编译。

正式 Release 构建会规范编译路径并关闭调试符号，避免把本机用户名和绝对路径写进交付的程序集。Debug 和 Verification 构建仍保留排错信息。重现本版时请使用相同 SDK 和依赖锁。可以对比独立输出目录中的 YumeCream.dll、YumeCream.exe 和运行配置文件的 SHA-256。安装包及整个压缩包的时间戳可能不同。不要从共用的增量编译缓存制作发布包。本轮曾观察到 WPF 的 GeneratedInternalTypeHelper.g.cs 在增量编译与干净编译之间不同，使用独立中间目录后复建结果一致。

## 数据与后续维护

- 本版数据库为 SQLite user_version 1，使用 WAL 和完整同步。records 表按种类与 ID 存档，单季内嵌剧集与文件版本，历史单独按会话保存。正常播放每约五秒只提交当前季和本次记录，收藏、长评和状态按修改的季度与设置写入，增删、导入、手动备份前和退出时走完整比较。播放器偏好原子替换 player.json。图片使用资料目录内的相对路径。
- 0.2.1 沿用 user_version 1。季度增加可空的 AutoStartSeconds，累计本轮正片有效秒数，达到 60 后封顶。首次根据仍有明确归属的旧历史补算。DraftActive 区分空白草稿和无草稿。文件级 EndedNaturally 标记播放内核已报告结束，旧档案未写入的值默认为 false。
- 视频路径指向原文件，抽样指纹用于重新关联。每次扫描只读必要片段，同名或多候选要人工确认。视频、字幕文件始终留在用户选择的位置。
- 迁移使用完整 ZIP。恢复先在临时目录核对清单、字节数、哈希与数据库完整性，再保存旧库快照。移动附件前将计划写入 .restore-pending.json。与季度数据一起提交 restore_commit 记录，重开时据此决定撤回附件替换或清理暂存。校验只能发现损坏，无法证明来源可信。恢复只选择自己的备份。
- 下次改数据库前要补版本迁移、迁移前快照和旧包回归。现在遇到更高版本会拒绝写入。云同步尚未实现，后续可依据季度、剧集、版本和会话的独立 ID 增加变更追踪、冲突处理和删除标记。避免让多台设备同时编辑同一个活动 SQLite 文件。
- 每次候选发布重新执行上述测试，更新变更记录、许可证与校验清单。先在隔离 Windows 标准账户验证安装、托盘退出、升级失败回退、卸载保留数据，再考虑扩大使用范围。
- 下一轮优先复测真实长片、HDR、多屏、复杂字幕、目录大规模变化与安装生命周期，之后再评估视觉微调、资料增强或同步。所有涉及外部账号、服务器、代理规则、公开发布和付费服务的改动都需要用户另行授权。

## 源码包与说明

项目源码包会收录已经人工核对的界面截图。新图片必须在独立离线片库中实拍，逐张检查内容，核查图片来源和隐私后，在 `build/SourceGuard.py` 中登记路径和 Git 对象 ID，并加入 `packaging/source.ps1` 的明确清单。任何其他 PNG 文件或替换截图都会被拒绝。更新 `docs/RELEASE.md` 时应保持标题版本与应用一致。提交前确认本机已运行新版 `./build/EnableSourceGuard.ps1`。
