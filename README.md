<p align="center">
  <img src="src/Art/YumeCream-A4.png" width="108" alt="YumeCream 柔卷图标">
</p>
<h1 align="center">YumeCream</h1>
<p align="center">在 Windows 上整理你的本地番剧，接着上次的进度看。</p>
<p align="center">
  <a href="README_EN.md">English</a> ·
  <a href="USAGE.md">使用手册</a> ·
  <a href="CHANGELOG.md">版本记录</a> ·
  <a href="DEVELOPMENT.md">构建与测试</a>
</p>

**Windows x64 · 0.2.10 · 私有候选版**

YumeCream 把同一部番的不同季度、正片、OVA 和特典收在一起。拖入本地文件夹就能开始使用。观看记录、收藏和长评保存在自己的电脑上。

![YumeCream 空库首页](docs/empty-library.png)

## 开始看番

1. **导入**　将文件夹拖进窗口。像 `作品名 S02E03.mkv` 这样的文件名可以帮助识别季度和集数。在「文件与版本」里可以修正归属。
2. **播放**　选择剧集，切换字幕、音轨或速度。暂停后可逐帧选取画面，默认截图不包含可关闭的字幕。压进视频画面的字幕会保留。
3. **续看**　下次打开首页，直接接着看。手动标为「看完」后，重播第一集也不会自动改回「在看」。

| 想做什么 | 操作 |
| --- | --- |
| 找到某部番 | `Ctrl + K` 搜索片名、别名、标签或拼音 |
| 收藏、标记状态、加标签 | 右键海报或点「更多」，点空白处收起 |
| 保存一帧 | 播放时按 `Ctrl + S`，或从相机菜单选择带字幕版本 |
| 调整界面大小 | 在设置里调整整体缩放，文字与控件一起缩放 |
| 换机或做备份 | 「设置 → 数据与备份」创建完整备份，视频另行保管 |

## 下载与安装

当前没有公开下载。默认安装版和便携版均带有自编的 libmpv、FFmpeg、.NET 10.0.16 桌面运行时和内嵌 MiSans 4.009，首次启动无需联网安装组件。另有 Lean 构建选项，沿用同一播放内核，使用本机字体和另装的 .NET 10 桌面运行时。见[打包说明](packaging/README.md)。

- **安装版**　运行 `YumeCream-0.2.10-Setup.exe`，按向导为当前用户安装。安装程序尚未签名。
- **便携版**　将 `YumeCream-0.2.10-Portable.zip` 完整解压到新的可写目录，保留 `portable.flag` 和所有 DLL，打开 `YumeCream.exe`。

两种版本各自存档。切换或升级前请先[备份资料库](USAGE.md#备份换机和更新)。

## 本地构建

按[开发指南](DEVELOPMENT.md)准备工具并阅读 [MiSans 协议](licenses/MiSans-Agreement.pdf)。在仓库根目录用 PowerShell 7 运行以下命令。第一行需要全新的输出目录，已有经校验的同版内核时可直接执行第二行。

```powershell
python -B build/native/core.py --output artifacts/local-core
./build/Release.ps1
```

应用源码包和[播放内核的源码与构建材料](build/native/README.md)分开准备。仓库不含字体文件或已编译的播放组件。项目文件和内部命名空间沿用旧名 AnimeDesk。

## 个人资料与网络

- 无需账号，可完全离线使用。程序不提供视频源，也不上传本地视频。
- Bangumi 资料补全、放送日历和当季发现均可选用。查询会发送所需的片名、条目编号或筛选条件。遇到网络问题时可继续访问本地资料。
- 备份 ZIP 未加密，可能包含个人目录、历史、评论、封面与截图。请妥善保管，反馈问题时请勿附上完整备份。

## 项目与许可

本仓库以 `v0.2.10` 为起点。此前的功能变化只见于[版本记录](CHANGELOG.md)，不包含旧提交或旧标签。首次开发先按[开发指南](DEVELOPMENT.md)启用本地推送检查。

自有代码采用 [GNU GPL 第 3 版](LICENSE)（`GPL-3.0-only`）。第三方库、字体等保留各自条款。对外分发条件仍在核查，见[第三方声明](THIRD-PARTY.md)和[发行前检查](LICENSE-AUDIT.md)。
