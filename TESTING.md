# YumeCream 变更验证清单

先读[开发环境与完整命令](DEVELOPMENT.md)，在 Windows x64 的 PowerShell 7 中从项目根目录执行。按影响范围选取下表中的检查，涉及多个范围时取并集。始终用隔离的片库、合成媒体和临时输出。不要把实际用户资料、截图、路径、令牌或原始日志附到 PR。

开发测试程序只在隔离资料中运行。模拟损坏或失联时，优先新建独立样本并切换临时登记，避免反复改写原件。安全软件报警时停止相关测试，保留现场，核对程序来源和操作范围。不得关闭防护、信任或改名重试。报告尚未执行的项目，另在隔离验证环境复测。

`CheckModuleBoundaries.ps1` 检查正常 Release 的主程序与小窗，禁止引入 tests 下的源文件、资源和工程。负例可在独立进程中设置 MSBuild 属性 `Verification=true` 验证拒绝测试输入。执行 `dotnet msbuild src/AnimeDesk.csproj -t:RejectVerificationPublish -p:Verification=true` 必须拒绝发布，改为 false 则通过。打包仍按逐文件许可清单审核。

## 分层验证

1. **日常开发**按下表选择受影响的模块和调用方。修复缺陷先补能复现问题的用例。相同代码、依赖和测试环境已有有效结果时，可复用并注明对应提交和验证范围。代码变化、环境变化或结果不完整时重测受影响部分。
2. **提交 PR** 后先看 GitHub Actions 的检查摘要。成功时无需再让 AI 逐行分析日志或重复同一套验证。失败时先看失败步骤和相关日志，定位后复测，再由 CI 核验修正。真实桌面、设备和人工验收仍按影响范围执行。
3. **重大重构和发布前**做完整回归与独立复查，覆盖相关模块的组合场景、旧资料兼容和失败恢复。需要主动全量验证时，在 Actions 中手动运行 YumeCream Windows。

### Windows 工作流怎样选择范围

每个 PR 和主线推送都保留必需检查。PR 对比目标分支与待合并结果，主线推送对比推送前后的完整差异。同一 PR 有更新时取消过期运行。主线各次运行互相独立，避免后来的文档更新取消尚未完成的代码验证。

按[并行检查与合并](CONTRIBUTING.md#并行检查与合并)验证独立 PR。例如 A 和 B 同时通过后，若 A 先合入且不影响 B，B 无需同步或重跑 PR 检查。若 A 改了 B 使用的接口，则先同步 B、补测调用方并等待新提交通过。两次合并都要核对各自的主线结果。主线会按[复验条件](#内核与合并复验)决定能否复用 PR 的测试结果。

- **始终执行**提交历史和隐私检查、检查器自测、许可及素材核验、源码包生成、与提交逐文件比对和发布说明版本核对。推送前检查和 CI 均允许自选作者及提交者邮箱，仍检查所有提交说明中的邮箱、密钥和个人路径，包括合并提交及其父提交。
- **轻量检查**仅适用于[文档清单](build/WindowsScope.py)内已有文件的普通内容修改，例如 README、使用说明、开发规范、架构决策和协作模板。省去内核重编、应用编译、播放及安装包测试。
- **完整检查**覆盖代码、测试、工作流、依赖、素材、许可及发布材料改动，也覆盖混合改动、新增、删除、重命名、文件模式变化、差异无法确认和手动触发。修改分类规则时执行 `python -B tests/WindowsScopeChecks.py`，同步补充允许和拒绝的样例。

### 内核与合并复验

- 代码 PR 仍要通过应用、播放、打包、许可和源码检查。仅复用本仓库成功主线构建的自编内核。内核源码锁、工具清单、编译参数、声明、工作流或缓存校验脚本变化会使键失效。按主线缓存键核验压缩包 SHA-256，再逐项检查清单、DLL 和声明。来源不明、缓存不可用或不完整时从源码重新构建。开发版和发布脚本不读取 Actions 缓存。
- 主线合并后只在两个父提交、文件树、内核清单、运行镜像均一致，命中可信缓存且能核实本仓库最近 24 小时内对应 PR 成功运行的情况下，复用该次应用及播放测试。证据不全就重跑。始终复验历史、隐私、许可和源码。代码合并后还会重新构建和比较两包，测试安装、重装和卸载。工作流摘要注明内核是否复用和引用的 PR 检查。
- 每周自动从源码重编。手动触发默认也从头编译，取消勾选 `cold_build` 可实测缓存路径。两种手动运行都会重做应用、播放及安装验证。
- 修改工作流时运行 `./tests/WindowsCoreChecks.ps1 -CoreDir artifacts/local-core`（包含真实内核和篡改拒绝）、`./tests/WindowsReuseChecks.ps1` 和 `./tests/WindowsParallelChecks.ps1`。备好离线依赖后用 `./build/WindowsParallel.ps1 -Offline` 在独立副本验证两组并行检查。安装与卸载仅由托管测试机执行。

## 选择检查

| 改动 | 入口 | 验收重点 |
| --- | --- | --- |
| 模块、编译项、进程契约 | `./build/Architecture.ps1`、`./build/CheckModuleBoundaries.ps1` 和 `dotnet run --project tests/PlaybackHostChecks -c Release` | 依赖方向、独立编译、交接和过期事件。验证范围见下文。 |
| 片库、匹配、备份、共用模型 | `./build/CheckWindows.ps1` | 构建主程序与小窗、检查字体和许可、编译播放测试、运行片库、交接、离线资料和备份检查。 |
| 截图库 | `./tests/RunShellChecks.ps1 -GalleryOnly -Keep` | 实际启动两次，生成百张合成图，检查主题、空库、键盘选图、全屏、搜索、相册、关联与隐私。退出前保留 8 字节的未完成副本，再次启动核验原图、残片、核对记录和提示。 |
| 播放、字幕、截图、交接 | `./tests/NativeCore/BundledPlayback.ps1` | 用自编内核和合成视频验证实际播放、字幕、两类原帧截图、续播、小窗及重启。 |
| 静音、隐藏、切集、播放设备 | `./tests/Mini/VerifySilence.ps1 -Cycles 60` | 有音轨的合成视频、有效的 Windows 播放端点和可检测的对照会话。手工补测拔出耳机、切换默认设备与恢复。 |
| 页面和弹窗 | `./tests/RunShellChecks.ps1 -Keep`，弹窗加 `-DialogsOnly` | 在交互桌面走完受影响操作，检查两种主题和焦点行为。 |
| 字体、缩放和主题 | `./tests/RunDpiChecks.ps1 -Keep` 和 `dotnet run --project tests/FontRetry -c Release` | 前者为离屏检查，后者覆盖授权、重试和离线行为。小窗单独实看。 |
| 界面响应与片库规模 | `./tests/RunShellChecks.ps1 -PerformanceOnly -Keep`、`./tests/RunScaleChecks.ps1` | 同设备、同数据比较启动、切页、内存与大库耗时，分别记录首次与再次运行。 |
| 内核或依赖 | `./build/LicenseCheck.ps1`、`dotnet run --project tests/LocalCore -c Release` | 核对来源、许可、载荷、缺失与篡改失败路径。库升级后重跑受影响的播放与长时测试。 |
| 开发入口 | `./build/StartDev.ps1 -NoLaunch` | 完整克隆中验证首次准备，缓存齐备后加 `-Offline`。开发档案与正式档案隔离。 |
| 归档、规范与发布材料 | `python -B tests/SourceGuardChecks.py` 和下方源码核对 | 文档路径与大小写、隐私、收录清单、逐文件一致性。二进制交付另按[打包说明](packaging/README.md)检查。 |

## 自动检查的边界

[模块检查](build/CheckModuleBoundaries.ps1)读取 MSBuild 实际编译项，包括隐式包含的源文件。它限制小窗跨目录使用的源码和工程引用，拒绝主程序加载小窗程序集或编入其内部源文件，核对普通播放与交接代码是否纳入对应的独立测试工程。增加同类代码时核对两个测试工程，不用扩大白名单来掩盖错误引用。

小窗允许共享的输入见[源码白名单](build/CheckModuleBoundaries.ps1)。包括内核加载、通信契约、字幕语言、连续轮廓、字体校验、排版与采样，字体资源仅思源黑体 Regular。主工程对小窗保留 `ReferenceOutputAssembly="false"`。变更资源时运行许可检查和产物核验。这些规则不提供操作系统级沙箱。

[Windows 工作流](.github/workflows/windows.yml)在既有必需检查内调用 [CheckWindows](build/CheckWindows.ps1)。[架构检查器](build/Architecture.ps1)使用 .NET SDK 自带的 Roslyn，不向发行版加入分析依赖。可用 `./build/Architecture.ps1 -ArtifactsPath $out` 保留 `architecture` 目录下的依赖清单。

小窗的系统圆角调用限于 [MiniWindow.Native.cs](mini/MiniWindow.Native.cs) 中 `MiniWindow` 的 `DwmSetWindowAttribute`。检查器验证 DLL、声明归属和实际入口，其他类型及改名指向别的入口的样例应被拒绝。评审核对只为自有视频窗口设置外形。隔离浮层测试另行读取系统外形提示，验证贴边时清除阴影并使用空区域。

| 层面 | 阻断项和适用范围 |
| --- | --- |
| 工程 | 分别检查 Debug、Release 与 Verification 求值的实际工程图。编译引用与仅构建引用均参与成环判断。对生产构建结束时的输入再核对，拒绝测试源码、工程外文件或未经静态清单确认的新增引用。 |
| 模块和类型 | 生产主程序和小窗各自在 Debug 与 Release 做语义检查。共享文件按各自编译上下文分析，合并 partial 和嵌套归属，忽略自引用。生成代码用于符号绑定。按[方向表](build/Architecture/Checks.cs)和强连通分量识别违规，报告示例链和位置。 |
| 依赖权限 | 按[决策 0012](docs/adr/0012-module-permissions.md)校验方向表。拒绝缺失或空置的模块、未知目标、重复和闲置权限，以及规则自身的直接或间接环。没有出向依赖的模块须登记空列表。只有生产语义检查全部通过后才判定权限闲置。 |
| 平台与模块归属 | 根据符号和程序集识别业务规则直接使用 WPF、Windows Forms、SQLite、受限原生接口和解码器的情况。按[规则表](build/Architecture/Checks.cs)拒绝未登记模块和跨职责 partial。合法适配器与越界用例都要通过预期检查。 |
| 页面与写入归属 | [写入检查](build/Architecture/Ownership.cs)拦截窗口直接遍历历史、绕过图库、重写查询及越权提交。检查明确的属性写入、常见集合修改、方法与方法组。新增合法与非法用法同步更新[样例](build/Architecture/Examples.cs)。常见局部变量别名、链式赋值和索引替换纳入检查。对已复制的列表操作应允许。字段别名、复杂分支合流和委托实际执行顺序仍需人工核对。 |
| 检查器本身 | 脚本会验证干净样例、跨 partial 类型环、模块环、反向依赖及混合工程引用环。泛型参数、外层类型、数组、元组与指针在实际引用处展开，别名与直接写法应产生相同结果，未使用的别名不构成依赖。分析工具退出码 0 为通过，1 为发现违规，2 为未完成分析。后两者均使检查失败。 |

测试专用注入入口与生成文件不当作生产手写类型统计。反射、动态载入、跨进程消息语义、控件绑定和持久化权限仍需审查与相应集成测试。设备静音和 NSIS 安装生命周期也不能由构建结果替代。

修改依赖规则时，在[样例](build/Architecture/Examples.cs)里加入允许和禁止的用法，在[验证脚本](build/Architecture.ps1)断言退出码和具体诊断。遇到 `Forbidden` 先检查调用方向和职责。出现 `Unused module permission` 时核对最后一个引用是否已删除，确认后收回该项。出现 `module policy cycle` 时按输出的环路消除反向权限，即使业务代码还没调用它也要处理。

### 只提示复核的信号

文件达 450 行、类型达 500 行、方法分支复杂度达 20、连续 5 个等价语句且合计至少 100 字符、类型依赖数达 15 时提示。相对整理前已记录的类型，依赖增长至少 25% 且至少 4 个也提示。未记录类型从 12 个依赖起提示。重复和复杂度属于语法启发式检查。`REVIEW ONLY` 要在评审中解释或拆出具体后续改动，不自动判定失败。变更阈值或观察基准时记录依据，边界变化按[决策 0007](docs/adr/0007-ownership-and-checks.md)评审。

### 可重复的性能测量

准备好隔离输出目录和解压后的便携程序目录。不同机器和同时运行的软件会影响耗时。以下把同配置首次进程启动与再次启动分组，不强制清空系统缓存。若要测重启系统后的冷启动，由测试人员在重启后单独记录首轮。重复跑时使用新的输出目录。

~~~powershell
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$stage=New-Item -ItemType Directory -Path (Join-Path '.work' ('perf-'+[guid]::NewGuid().ToString('N')))
$demo=(Resolve-Path './dist/YumeCream').Path
& {foreach($n in 1..3){python -B -X utf8 tests/StartupChecks.py $demo --theme 浅灰}} *> "$stage/launch.log"
python -B -X utf8 tests/NavigationChecks.py $demo --rounds 2 --sample *> "$stage/navigation.log"
./tests/RunShellChecks.ps1 -PerformanceOnly -Keep *> "$stage/shell.log"
./tests/RunScaleChecks.ps1 -OutputRoot $stage.FullName *> "$stage/scale.log"
$old=$env:YC_HANDOFF_ROUNDS
try {
    $env:YC_HANDOFF_ROUNDS='10'
    ./tests/NativeCore/BundledPlayback.ps1 -Keep *> "$stage/handoff.log"
} finally { $env:YC_HANDOFF_ROUNDS=$old }
python -B -X utf8 tests/PerformanceBaseline.py --launch "$stage/launch.log" --navigation "$stage/navigation.log" --shell "$stage/shell.log" --scale "$stage/scale.log" --handoff "$stage/handoff.log" --output "$stage/performance.json" --require-complete
~~~

`YC_HANDOFF_ROUNDS` 仅对验证入口生效，允许 1 到 30 轮。确认每次子进程退出、窗口释放、私密会话无写入。对比首次和强制回收后的句柄、私有字节、工作集和弱引用数。若出现持续增长，记录轮次和环境并单独跟踪原因。`--require-complete` 要求日志完整，耗时或内存的单次高值不阻止合并。原始日志可能含本地路径，分享前审查汇总。

## 文件归属的顺序测试

[片库回归入口](tests/LibraryChecks/Program.cs)在本机与 Windows CI 的 `CheckWindows.ps1` 中运行。先检查固定复现，再执行[随机操作序列](tests/LibraryChecks/OwnershipRandomChecks.cs)。默认从种子 1227 开始跑 3 轮，每轮按两种初始顺序执行，包含先扫目录与直接指定季度两条路线。对照逻辑独立维护集号、版本、默认、进度、历史、截图和已看状态，按步骤核对并比较等价顺序的结果。

需要扩大范围时，在仓库根目录运行以下命令。每轮种子加一。失败信息包含单轮重放参数、操作顺序、期望和实际结果。请保留触发条件，将确认的问题补成固定回归。

```powershell
dotnet run --project tests/LibraryChecks -c Release -- --seed 20261227 --rounds 40
dotnet run --project tests/LibraryChecks -c Release -- --seed 1229 --rounds 1
```

- [集号来源](tests/LibraryChecks/NumberOriginChecks.cs)覆盖自动扫描后指定季度、目标偏移、手动类型和旧档案。显式跨季记忆还需核对同一发行季和其他发行季的下一集。
- [原位覆盖](tests/LibraryChecks/OverwriteChecks.cs)覆盖同路径往返、同内容异路径、手动解绑、目录重映射及保存失败。校验视频版本总数和每次返回的 ID。
- [重复路径](tests/LibraryChecks/DuplicatePathChecks.cs)覆盖同名、路径别名、不同顺序、三方冲突、旧备份和标识缺失。只解除用户选中的错误关联，核对剩余项通过验证后能播放。
- [内容检查](tests/LibraryChecks/ContentCheckTests.cs)验证保留原长度和时间的换版、只改时间、单文件与目录、取消及写入占用。[扩展路径](tests/LibraryChecks/ExtendedPathChecks.cs)在本机建立长目录、尾点和尾空格样本。UNC 与设备路径只做字符串判断，不访问共享目录。
- [文件身份随机回归](tests/LibraryChecks/IdentityRandomChecks.cs)复用上面的种子和轮数参数，每轮再执行两种顺序，交错普通与扩展路径、同时间换版、纠错、迁移、解绑和重开。[旧档随机回归](tests/LibraryChecks/LegacyRandomChecks.cs)再加两条直接指定季或扫描后手动确认的序列。三套共用参数，每轮共六条，分别输出序列数和步骤数。
- [播放交接检查](tests/PlaybackHostChecks/OpenChecks.cs)模拟异步核验期间换版、移除和切换重看轮次。[自编内核运行检查](tests/NativeCore/BundledPlayback.ps1)的 identity 阶段使用独立资料及两条等长、可解码的合成视频。检查直接小窗、手动续播、快速关窗、切集时拒绝错误版本，核对保护标志和 SQLite 重读结果。
- 随机顺序中分别注入 IO 异常和 SQLite 触发器中断。先用独立连接读回，再另存一项无关偏好、重开、显式重试，检查没有失败的改动残留。

### 无样本旧档与播放准备

- [旧资料矩阵](tests/LibraryChecks/LegacyFingerprintChecks.cs)直接修改隔离 SQLite 的 JSON 载荷，核对缺字段、空白、空串与空值、大小已知或未知、取消及失败回滚。恢复转换前后的 ZIP，验证原默认、已看、84 秒进度和截图保留。
- [真实队列和检查点](tests/LibraryChecks/PlaybackOwnershipChecks.cs)把新版播放到 7 秒后关闭数据库并新建连接读回，旧队列、过期回调和等价重复路径必须被拒绝。实际内核检查另用两条可解码视频，核对新版从 0 秒起播。
- [播放路径检查](tests/LibraryChecks/PlaybackClaimChecks.cs)对照全量判断，常规检查限制小库重复核验的内存分配，不按机器耗时阻断。若需同口径微基准，在新的 PowerShell 进程执行下列命令。full=True 模拟旧版全量标记和两次集合构建，full=False 为当前路径的读前与读后检查。报告预热后三次测量中位数，不含文件读取和解码。

~~~powershell
$env:DOTNET_TieredCompilation='0'
$env:YUMECREAM_CLAIM_BENCH='1'
dotnet run --project tests/LibraryChecks -c Release -- --seed 1227 --rounds 1
~~~

## 主窗口和档案任务回归

- [历史回看](tests/LibraryChecks/HistoryReplayChecks.cs)在点击时核对原会话、季、集和版本。两条同 ID 文件即使一条已失联也不可按顺序选择。渲染后移除、移季、撤销或原位换版不能改播其他文件。唯一来源仍回退五秒。隔离界面验证重启后首次加载内核时更换来源和默认版本变更。
- [缺集](tests/LibraryChecks/PageQueryChecks.cs)按预期范围内可用的正片整数集号去重。完结采用已知总数，其他情况只取已缓存的已播集数。附加内容、重复集、小数和范围外集号不能填补空缺。详情最多展开 5,000 集的范围。
- [筛选恢复](tests/LibraryChecks/ShelfRecoveryChecks.cs)验证异常旧档、不同区域的数值、无关保存与重开。手动导入仅在首页或番剧库同步清筛选。自动扫描、指定季关联、取消及失败保留原条件。配合[提交测试](tests/LibraryChecks/ImportCommitChecks.cs)检查写入次数、失败回滚和重试。

- [列表与统计](tests/LibraryChecks/QueryChecks.cs)和[首页与剧集](tests/LibraryChecks/PageQueryChecks.cs)不创建窗口。核对多条件筛选、系列分组、缺集、收藏夹、重看、年份及默认版本与续播版本不同的情形。
- [档案协调](tests/LibraryChecks/CoordinationChecks.cs)使用临时目录和 SQLite。检查修改失败后重试、排队取消、恢复意图失效、重复关闭和目录监听替换后的旧事件。失败的备份应保留原成品，失败的保存仍允许显式重试。
- [图库目录和分组](tests/PlaybackHostChecks/GalleryCatalogChecks.cs)及[文件操作与恢复](tests/LibraryChecks/GalleryFileChecks.cs)进入常规 Windows 检查。核对截图令牌冲突、版本顺序、跨相册、SQLite 中断、换盘、并发改写、缺图备份、删除中断及失联恢复。
- [原始像素预览](tests/GalleryVisualChecks.cs)在 100 图阶段控制 4K 原图的解码顺序，检查缩略图存在或缺失、适应窗口、滚轮、切图、同帧换版、关闭及迟到回调。离屏 WPF 组合不同 DPI 和应用缩放，不能代替实机多屏验证。
- `./tests/RunShellChecks.ps1 -GalleryStress -Keep -TimeoutSeconds 300` 在独立测试资料中额外执行 [WPF 控件压力测试](tests/GalleryVisualChecks.cs)。记录 100、1000、5000、10000 张小图的首屏、30 次跳滚、缓存和重开四次后私有内存。首组包含预热。读数来自离屏控件，不等于实屏帧率。另以 512 像素合成图验证缓存淘汰。
- [迁移与备份](tests/LibraryChecks/GalleryMigrationChecks.cs)、[图片状态](tests/LibraryChecks/GalleryPictureChecks.cs) 和 [删除事务](tests/LibraryChecks/GalleryRecoveryChecks.cs) 随 LibraryChecks 运行。覆盖完整安全快照回退、再次备份和移除失联登记，核验旧包、相册、同帧双图、原图与摘要。模拟空副本、仅写文件头、混合批次和计划改名受阻，重启两次再验证独立删除、迁移和重定位。保留原图或凭据冲突、解码失败、占用、取消、SQLite 中断、回收前后与提交前后重启反例。默认模拟回收站，真实回收测试只在隔离 Windows 环境显式设置进程变量 `YC_GALLERY_RECYCLE_TEST=1`，仅回收本次生成的测试图。
- [版本筛选](tests/PlaybackHostChecks/GalleryCatalogChecks.cs)覆盖字幕、日期与格式组合、同帧组预览和收藏。`-GalleryOnly` 实际导出匹配版本，检查文件数量、字节一致、同名保护、预取消和明暗主题下的导出数量。
- [旧档图片引用](tests/LibraryChecks/GalleryArtworkChecks.cs)随 LibraryChecks 覆盖封面、背景、首页图、同帧双图、跨盘同名图、提交前新增引用、保存失败回滚、重启及备份恢复。迁移用例同时覆盖旧档相对路径的不同写法、完整快照回退和再次备份。`-GalleryOnly` 用 WPF 核对恢复后背景和截图均可解码，用合成色块逐像素检查首页横卡、片库、收藏与详情的遮挡。覆盖缓存预热、关闭遮挡、重启、普通封面回退和预览主动显示单图。
- [图库备份完整性](tests/LibraryChecks/GalleryBackupChecks.cs)随 LibraryChecks 运行。覆盖默认和自定义目录、空图、PNG 截断、等长损坏、分块读取、调色板与校验值、JPEG 内嵌缩略图、精度、分量及行数、BMP 尺寸、位深、压缩及行跨度、旧包、重名保护、恢复前快照、修复前后轮换优先级、当日重试及替换前文件变化。`-GalleryOnly` 另用 [WPF 编解码样本](tests/GalleryCodecChecks.cs)验证原图受损后已有好包仍能恢复，含不能仅靠结构发现的 JPEG 量化表损坏。缩小解码不能证明每个像素都完好。
- [修改前快照轮换](tests/LibraryChecks/GalleryRotationChecks.cs)随 LibraryChecks 验证新旧包混排、清单未标明的损坏、原图修复、自动与手动两条队列、摘要不一致、缺少 ZIP 条目、文件占用和外来文件。另测有正常标记的 ZIP 写后损坏、容量上限和核验时取消。`-GalleryOnly` 检查临时读取失败、备份期间出现同名目标、正常覆盖及实际轮换的解码次数。每日备份独立使用 BackupChecks 的轮换用例。
- [档案删除](tests/LibraryChecks/GalleryArchiveDeleteChecks.cs)与[旧档丢失登记](tests/LibraryChecks/GalleryOrphanChecks.cs)使用隔离 SQLite 和模拟回收站。覆盖断盘、同名不同季、备份期间新增计划、日志被占用、事务失败后无关保存、重启、混合批次、取消、确认失效及原件和核对记录保留。`./tests/RunShellChecks.ps1 -GalleryOnly -Keep` 另验档案删除的确认与拦截、图库人工核对弹窗和实际重启。
- `./tests/RunShellChecks.ps1 -GalleryHd` 单独运行[高清基准](tests/GalleryHdChecks.cs)。启动前需至少 3 GiB 临时空间，生成期间余量低于 1 GiB 时停止。96 张不同的 1080p、4K、竖图和超宽图覆盖冷暖缓存、完整内容校验、连续与跳跃滚动、切图、缩放和释放。另测万条资料的搜索、单张与批量收藏及 SQLite 保存。报告应用缓存和逻辑读取量，分别记录界面响应与加载完成耗时。离屏结果不作实屏帧率或 CI 耗时门槛。
- `./tests/RunDpiChecks.ps1 -Keep` 覆盖截图库。实机另验拖入、跨应用拖出、剪贴板及外置磁盘，使用临时副本，勿清空回收站。
- [图库与导出](tests/PlaybackHostChecks/GalleryChecks.cs)覆盖保存失败、旧资料缺 ID、收藏去重、过期来源、锁定目标、复制失败和临时文件清理。图像预览及收藏不应更改进度。
- 以上随 CheckWindows 执行。另在隔离桌面运行 `./tests/RunShellChecks.ps1 -Keep` 和 `-DialogsOnly`，检查详情页收藏及回看、真实重启、备份等待时连续关闭、设置分区与弹窗。再用 `./tests/RunDpiChecks.ps1 -Keep` 核对两种窗口尺寸与明暗主题。离屏结果与桌面缩放分别记录，比较历史页时注意生成样本的时间。

## 高风险场景

[续作匹配回归](tests/MetadataChecks/SequelMatchChecks.cs)使用合成片名与模拟响应，覆盖正反批次、缺失别名、关联冲突、改搜、保存失败与取消。[请求测试](tests/MetadataChecks/BangumiThrottleChecks.cs)检查缓存、限流和离线。两者随 `./build/CheckWindows.ps1` 运行。手动匹配窗口的前作提示在 `./tests/RunShellChecks.ps1 -DialogsOnly` 中验证切换搜索词及取消。不要把实片路径或联网响应提交到仓库。

- [匹配会话](tests/MetadataChecks/ManualMatchChecks.cs)覆盖输入改回同名、迟到搜索、关窗重开、预览返回、同一条目被占用、确认中切档与失败后重试。用锁定字段、草稿和旧进度核对序列化后重新读取的结果。
- [发现会话](tests/MetadataChecks/DiscoveryChecks.cs)用本地模拟传输核对日历、离线分类、翻页失败、切走又返回、旧封面和跨档回调。[请求归属](tests/MetadataChecks/RequestChecks.cs)区分局部取消与全局停止，测试排队导入、过期冷却、超时、代理失败与限流。[资料详情](tests/MetadataChecks/DetailChecks.cs)检查手改恢复与批次确认。
- 上述用例均由 `dotnet run --project tests/MetadataChecks -c Release` 默认运行。使用临时目录和合成条目，独立测试入口递归编译资料模块。序列化读回不替代 SQLite 事务与恢复验证。
- 界面回归用 `./tests/RunShellChecks.ps1 -DialogsOnly` 查看焦点、提示、字段勾选与取消。完整 `./tests/RunShellChecks.ps1` 另验发现和设置跳转。切换输入和页面后检查旧结果不能覆盖当前内容。按界面清单核对双主题、缩放和离屏渲染。

| 操作 | 期望结果 |
| --- | --- |
| 编辑、删除、清历史、变更封面或退出隐私时写入失败 | 在隔离测试库中分别模拟 IO 错误与 SQLite 事务中断。核对当前窗口、其他草稿和播放位置，随后保存其他内容、退出重开、重试一次并再重开。原始媒体不变。 |
| 编辑期间资料更新 | 未手改的联网字段保留最新值，明确手改的字段保留用户输入和锁定。 |
| 导入、迁移、解除关联或批量重新归属时写入失败 | 原季、集、文件、版本、目录规则、忽略路径、历史和截图均维持原归属。旧档案同号记录不可跨季误迁移，确认归属不唯一时停止。 |
| 整季改号、交换集号、只移动部分版本、明确添加本季视频 | 按原始归属一次规划。正负偏移、颠倒请求及片库顺序后重开，核对已看、继续观看、播放位置、截图、历史和默认版本。原集仍有版本时保留原集已看。目标已有有效默认版本时保留该选择。其他待确认文件不随批量操作自动确认。 |
| 文件名识别超时及恢复 | [分季专项](tests/LibraryChecks/SeasonScanChecks.cs)在扫描边界分别模拟第一集、第二集或两集超时。核对旧档分批同名、独立文件、两集互换、历史和截图隔离、无法消歧的旧引用、手动纠错和无变化重扫。与[实播样本](tests/NativeCore/BundledPlayback.ps1)分开记结果，注入超时不能证明历史故障的成因。 |
| 同集多版本争用与恢复写入 | 种子 5228、5229，切换新发现和待恢复文件的目录顺序、反转或打乱输入。核对文件 ID、已看、默认版本和冲突原因。统计解析与保存回调次数，独立连接对照 SQLite 的 `data_version`。完整扫描后分别只读一侧、再次超时、独占文件并重启。确认三方争用、跨季手改、明确解绑及其他类型互不干扰。移走占用版本、注入事务中断、无关保存后重开并重试。 |
| 同目录混放多季、多部及同名作品 | 批量预览仅含选中季同目录、同类型版本。滚到末行，核对数量、目标与合并提示。预览后改变文件归属、目录规则或目标占用，提交必须拒绝旧计划。取消、失败和重试不得改变其他季。 |
| 添加本季视频 | 第一季目录偏移 +12、第二季第 13 集手动看完。指定第二季添加 S02E01 后仍是未看的第 1 集。核对同季规则、跨季规则、手改集号、特别篇、版本合并及同名档案。确认前替换同大小文件、变更默认版本、目标或规则、启动播放，均不得带入过期计划。 |
| 同路径换版叠加目录冲突 | A 解绑后在原路径导入 B，明确指定真实季度。反复解绑和交替挂回两个版本，逐步核对各自 ID、进度、历史、截图与默认版本。保存失败后先做无关保存，再重开重试。多候选或证据不足时不能自动认领旧档案。 |
| 迁移到已忽略或已解绑的位置 | 双向迁移、子目录及路径别名在预览和提交时均需检查。冲突旧库连续重扫、尝试显式导入、重启均不得擅自解除忽略、恢复原版本或错误续播。 |
| 目录冲突待确认 | 区分带原始识别信息的临时档案、旧库有明确冲突证据的档案和同名正式番剧。不可用临时档案绑定目录、补全资料或承接显式导入。手动指定真实目标后再扫下一集，核对有资料或引用的档案依然保留。 |
| 旧观看记录缺少集标识 | 原季内文件唯一时，跨季移动后核对历史、截图和自动计时。本轮 59 秒移入后各看 1 秒，只有目标季达到阈值。覆盖重复标识、不同轮次、手动状态、已删历史、空计数与失败重开。 |
| 迁移根目录和子目录、打开旧规则冲突的片库 | 预览与提交均检查路径等价、季度与偏移。等效规则只生效一次，冲突不自动覆盖。颠倒规则顺序再扫描，新文件必须保持待确认。用两套主题实际打开批量修正和目录预览，回车取消，检查原值及冲突提示。 |
| 播放器启动中断 | 分别在显示前、只创建句柄后关闭。测试内核尚未就绪的错误路径，只出现一次提示，宿主仍可操作，控制层和解码器释放，静音保护、设置不变，随后可重试。独立记录图形句柄与托管窗口数量。 |
| 快速隐藏、恢复、再隐藏，或结束测试子进程 | 最新请求单独收到确认，旧回执无效。检查输入和输出管道结束，原播放器不自动出声。 |
| 手动标记看完，再打开第一集，切到小窗后返回 | 手动状态不回退。同一会话不中途重复计时，进度仍指向同一文件版本。 |
| 连续观看时长与自动标记 | [计时回归](tests/PlaybackHostChecks/FrameInspectionChecks.cs)分别验证普通播放器和小窗，从 1 到 60 帧及标称 24 帧但中间每四秒才换帧的样本，覆盖 0.25、1、1.25、2、4 倍速、60 秒及 900 秒。核对实际时长、覆盖区间和一分钟门槛。暂停、隐藏、换速、跳播、停滞、预览及切集不补记。小窗在两帧间跳转也保留保存间隔。分开报告模拟时钟与实际播放、暂停、重启结果。 |
| 更换文件归属后收到旧播放消息，或恢复备份时旧任务完成 | 拒绝过期写入，不复活已删历史，不覆盖新片库。 |
| 进度保存同时遇到其他写入或后台快照 | 首次写入及重试都要让出界面。释放锁后重开核对最新记录。隐藏窗口退出时保存失败，保留草稿、历史和重试入口，隐私隐藏期间不弹出窗口。 |
| 自动备份与资料编辑交错 | 在有效播放与进度保存之间修改同一季，另测写入中断后收藏。用独立档案恢复自动备份，核对位置、历史、计时与收藏一致，后续保存不重复登记。 |
| 监控扫描与用户操作交错 | 移除的目录不能被旧扫描恢复。只丢弃已核验且仍在播放的同一版本的过期占用结果。档案整理后旧评价页不能报告保存成功，已有草稿仍受保护。 |
| 文件监听与延迟写入 | [目录回归](tests/LibraryChecks/FolderMonitorChecks.cs)验证启动补扫、首次写库失败、保留订阅、根目录被替换、整文件或字节范围锁及解除。目录变为视频也必须尊重解绑，手动选回文件仍可恢复。首次进度上报前整理临时档案不得移动正在读取的版本。 |
| 同路径分段写入或多次换版 | 待确认的覆盖归档保留原版本及历史。修正预览和提交对目标集号判断一致，两个真正的目标集仍须阻止自动归属。 |
| 老板键、最小化与输入交错 | 小窗返回时快速隐藏和恢复，保持默认暂停。单击后立刻最小化不得继续播放。持写锁和双图编码期间分别测量从热键消息到窗口隐藏的延迟，另核对音频会话。 |
| 小窗交接与截图确认 | 在普通播放器关闭、小窗尚未建立时隐藏再恢复，分别验证默认暂停及用户允许继续。返回后先逐帧再播放，首次明确播放才恢复普通音轨。老板键打断隐私截图时，检查模态调用返回且没有新图片。 |
| 隐私播放、进度预览、逐帧、截图 | 隐私播放不写观看记录。预览等操作不额外累计观看时长。 |
| 从主程序直接开小窗、连续切换、隐藏再恢复、模拟子进程异常 | 无意外声音，无残留解码器或输入钩子，异常退出后重启不自动有声播放。 |
| 开启完全离线再导入，网络恢复后重新打开 | 不发起外部请求，缓存与手改数据可用。另测用户主动授权后遇到限流与断网的退避。 |
| 旧库升级、空间不足或恢复中断，随后重启两次 | 旧档案可恢复，失败不覆盖原件，迁移不重复生成记录。详见[备份专项](tests/BackupChecks/README.md)。 |
| 截图保存失败或原片移走 | 已写出的原图保留。模拟双图第二条登记失败，先重试再收藏，重启只出现一条。重看后补发上一轮自然结束消息，位置、结束标志和磁盘检查点均不得改变。 |

### 界面实测

用 `tests/Playback/samples.ps1` 生成合成片，将样片目录及独立输出目录传给 `tests/Playback/PlaybackChecks.csproj` 的可执行文件。核对普通窗口、最大化、全屏和还原的原生区域、任务栏边界与浮层四边。另在对比色背景上截取含窗口外沿的真实桌面画面，对照亮暗片源、黑边及控件显隐。检查小窗完全隐藏及只留提示条时没有残影，恢复后仍能操作。视频原帧和离屏控件图无法验证桌面合成效果。

执行 `python -B -X utf8 tests/MiniOverlayChecks.py`，在隔离桌面验证小窗跨屏尺寸、浮层和正文采样。可显式给 `--verified-fixture` 传入已获授权的临时字体测试目录，检查可选字体和损坏回退。不要分享字体测试目录。此脚本为本机验证，需准备与启动截图脚本相同的 Python 图像依赖。

1. 使用空库及合成片库，在浅灰、深灰主题检查常用窗口与最窄可用宽度。长片名、空列表和加载失败不能遮住主要操作。
2. 分别记录 Windows 100%、125%、150% 下的实际显示。应用内比例单独测试默认值和两端，检查菜单、弹窗、文字清晰度及裁切。条件具备时将窗口移到另一块不同 DPI 的屏幕。
3. 检查鼠标快速扫过、按下后移出、键盘焦点、Esc、点击空白关闭、动画中快速切页。更换字体或缩放时保留输入和播放状态。
4. 对照[界面规范](DESIGN-SYSTEM.md)查看实际截图。缺少设备、显示比例或音频端点时，写明缺测项和原因。离屏图不能替代真实桌面记录。

### 普通播放器与截图

1. 运行 `dotnet run --project tests/PlaybackHostChecks -c Release`。[截图请求测试](tests/PlaybackHostChecks/CaptureSessionChecks.cs)使用临时文件，替换取帧、确认和剪贴板操作，验证超时、重复按键、迟到回调、同名冲突、第二张写入失败、重试和清理。[时间线测试](tests/PlaybackHostChecks/FrameInspectionChecks.cs)验证定位、逐帧、片尾、预览前后真实时长和关闭时的结算。两项都随 CheckWindows 运行。
2. 执行 `./tests/NativeCore/BundledPlayback.ps1 -Keep`。通过 WPF 控件选择双图、预览和收藏，重新打开隔离资料验证原图和收藏。截图后应先归还输入控制权，定位或编码中切集、交接时不能出现迟到图片或登记。
3. 本地准备好自编内核、SDK、字体、支持 drawtext 的 FFmpeg 和 StartupChecks 的 Python 环境后，执行 `python -B -X utf8 tests/Playback/RunCaptureChecks.py`。也可传 `--fixture` 指向由 `./tests/Playback/samples.ps1 -Capture` 生成的目录。隔离桌面实测 1080p 帧号、SRT、ASS、逐帧、焦点、关闭、缩略图与临时文件。比较同尺寸的菜单和预览。浮层截图不代表底层视频窗口合成。
   同一入口还核对同名同大小同时间戳的字幕更新和失败重试、关键帧之间的预览帧号、截断副本提前结束时的提示和回退、各显示器上的窗口位置恢复。只截断测试目录内的独立副本。不同缩放的实体屏幕另测全屏往返与重启。
4. 检查真实剪贴板、文件对话框和物理拖放前先确认有独立测试环境。记录操作方式，区分模拟回调、WPF 事件、离屏渲染和真实设备。确认保存失败后原有 PNG、历史和截图来源仍在。

检查边界时一并运行 `./build/Architecture.ps1` 和 `./build/CheckModuleBoundaries.ps1`。新增截图或播放状态规则应同时进入独立播放测试和无窗口测试。检查器拒绝从截图核心反向使用播放窗口、解码器或存储，示例见[架构样例](build/Architecture/Examples.cs)。

### 源码核对

在未提交的工作区先运行 `git diff --check`，核对新增、删除与未跟踪文件。新增文档检查相对链接、大小写和 [source.ps1](packaging/source.ps1) 的收录范围。保留明确的文件清单，避免把目录里的临时笔记带进源码包。

在完成提交的完整克隆中，选用新的临时输出目录运行以下命令。

~~~powershell
python -B build/SourceGuard.py
if ($LASTEXITCODE) { throw 'Source guard failed' }
$out = Join-Path 'artifacts' ('source-check-' + [guid]::NewGuid().ToString('N'))
./packaging/source.ps1 -OutputDir $out
./build/SourceDraft.ps1 -Directory $out
~~~

历史检查针对当前提交及其祖先。归档校验把压缩包逐文件与当前提交比较。未提交的新文档不在该提交内，不能用旧提交的通过结果为新文件背书。上述步骤只生成本地核验材料。

## 在合并请求里写什么

写清修改范围、保持不变的行为、实际运行的命令或操作、结果、未测项和原因。失败后说明复现方法与回归用例。公共契约列出调用方及兼容策略，数据变更同时说明回滚代码与恢复数据的办法。只有实际执行过的项目可以标为通过。
