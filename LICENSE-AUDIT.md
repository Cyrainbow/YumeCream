# YumeCream 0.2.10 许可与发布检查

**当前仅作 Windows x64 私有候选，未批准对外分发。** 安装版和便携版均使用自编播放内核、内嵌 MiSans 和自包含的 .NET 10.0.16。组件与随附材料见[第三方声明](THIRD-PARTY.md)。以下检查针对这两个成品。0.2.9 的测试目录、旧包和旧核查记录不能代替本版验收。

## 仓库与素材

- 项目自有代码采用 [GPL-3.0-only](LICENSE)。保留版权、许可、适用的修改说明和日期。分别核查源码、历史标签、分支、草稿、附件和自动化日志。即使仓库保持私有，向协作者提供副本前仍需核查适用的分发条件。
- 核对原始图标、ICO、安装向导图片、空库截图和协议文件的来源及可使用范围。源码库排除 TTF、外部 DLL、下载缓存和构建产物。检查成品和源码中是否混入个人路径、凭据、代理配置、资料库、字幕、真实视频、海报及截图。
- 核查 [Bangumi API](https://bangumi.github.io/api/) 的调用方式和[资料使用条件](https://bangumi.tv/about/copyright)，特别是署名、缓存、导出和演示素材。获取资料的权限与再分发权限分别确认。

## 二进制分发的待核事项

| 对象 | 核查内容 |
|---|---|
| MiSans 4.009 | 对照[小米协议第 2 条](https://hyperos.mi.com/font-download/MiSans字体知识产权许可协议.pdf)，核对「设置 → 关于」署名、版权行、[随附协议](licenses/MiSans-Agreement.pdf)和 `YumeCream.dll` 内三个原始字重。确认同一程序集中的字体能否作为独立数据处理，并核查下游修改应用、镜像及转发整包时能否同时满足字体条款与 GPL。开发用系统字体选项不改变这两个成品的授权问题。 |
| 播放内核 | `licenses/native-manifest.json` 列出自编 libmpv、6 个 FFmpeg DLL 和 28 个 MSYS2 DLL。逐项核对 `licenses/native/`、实际链接配置、源码、补丁、版权、NOTICE 以及许可版本与例外。FFmpeg 启用 GPL 和 version3，复核 nonfree 保持关闭。关注 shaderc 的静态依赖、libdovi 的 Rust 依赖、编译器运行库和运行时加载项，另按分发地区评估编解码专利。仅检查 DLL 导入表无法覆盖这些事项。 |
| .NET 与 WindowsDesktop 10.0.16 | 对照[微软逐文件说明](https://github.com/dotnet/core/blob/main/license-information-windows.md)和[本版文件表](THIRD-PARTY.md#windows-运行时)复核。对 `coreclr.dll`、`Microsoft.DiaSymReader.Native.amd64.dll`、`PresentationNative_cor3.dll`、`vcruntime140_cor3.dll`、`wpfgfx_cor3.dll` 按 [.NET Library License 第 3 条](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm)分别核实随应用分发、分发方和外部最终用户接受条款、责任及限制。对 `D3DCompiler_47_cor3.dll` 核对 [Windows SDK 条款](https://learn.microsoft.com/en-us/legal/windows-sdk/license)及[再分发清单](https://learn.microsoft.com/en-us/legal/windows-sdk/redist)。分别确认安装包和便携包的处理方式及其与 GPL 的关系。 |
| 数据库与安装器 | 将 `YumeCream.deps.json` 与实际文件及还原包逐一比对。核对 Microsoft.Data.Sqlite、SQLitePCLRaw、SQLite 引擎及扩展的来源、许可、修改和告知。安装版另查 NSIS 3.13、插件、压缩模块和卸载程序。 |

## 对应源码与成品验收

1. **核对源码范围**　应用源码包和内核源码材料分开准备。核对本版应用、libmpv、FFmpeg、适用传递依赖的源码、接口定义、补丁、子模块、配置和编译安装脚本。逐项记录排除系统库、通用工具或独立组件的理由。GitHub 自动源码快照、软件包配方和文件哈希都无法单独证明材料完整。
2. **检查下载方式**　如采用 [GPLv3 第 1 条和第 6(d) 条](https://opensource.org/license/gpl-3.0)的网络分发方式，在二进制下载处提供同等便利、无需额外付费的完整对应源码入口，持续核实可访问性。核查随包许可、无担保说明和适用的界面告知。
3. **独立复建与解包**　从干净环境用候选材料构建，逐项对比安装版和便携版的共用文件、35 个播放组件的 SHA-256、内嵌字体、许可及清单。保留版本和校验记录。另在隔离 Windows 环境验证离线启动、安装、升级、回退及卸载保留资料。

完成上述核查后，再分别决定源码可见范围和二进制分发范围。打包检查通过仅说明对应的技术检查已完成。
