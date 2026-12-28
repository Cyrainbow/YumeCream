<p align="center">
  <img src="src/Art/YumeCream-Cloud01.png" width="92" alt="YumeCream 奶油云朵图标">
</p>

<h1 align="center">YumeCream</h1>

<p align="center"><strong>把硬盘里的番剧整理成片库，打开就能接着看。</strong></p>
<p align="center">Windows x64 · 本地播放 · 离线可用 · 无需账号</p>
<p align="center">
  <a href="README_EN.md">English</a> ·
  <a href="docs/screenshots/README.md">界面预览</a> ·
  <a href="USAGE.md">使用手册</a> ·
  <a href="docs/RELEASE.md">发布说明</a> ·
  <a href="DEVELOPMENT.md">开发指南</a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/home-dark.png">
  <img src="docs/screenshots/home-light.png" width="100%" alt="YumeCream 首页，继续观看第六集并浏览最近添加的番剧">
</picture>

<sub>截图来自 Windows 实机。片名、封面和进度均为演示内容，第一次启动时是<a href="docs/empty-library.png">空白片库</a>。</sub>

## 昨天看到哪里了？

YumeCream 会记住上次播放的季度、剧集、视频版本和时间。即使只是想回看第一集，手动标记的「看完」也会保留。

| 整理片库 | 看番与记录 |
| --- | --- |
| 从文件夹导入，按作品、季度和集数整理 | 切换字幕、音轨、倍速，暂停后逐帧选图 |
| 区分正片与特别篇，手动修正识别结果 | 用 `Ctrl + S` 保存原帧，默认隐藏可关闭的字幕 |
| 按片名、别名、拼音或标签搜索 | 收藏、评分、写长评，查看历史和个人统计 |
| 按需从 Bangumi 补全封面和简介 | 导出片单，或将整份个人资料库备份到本地 |

<table>
  <tr>
    <td width="50%"><a href="docs/screenshots/library.png"><img src="docs/screenshots/library.png" alt="深灰模式下的番剧库"></a></td>
    <td width="50%"><a href="docs/screenshots/episodes.png"><img src="docs/screenshots/episodes.png" alt="浅灰模式下的剧集与观看进度"></a></td>
  </tr>
  <tr><td align="center">按系列浏览</td><td align="center">选集与续看</td></tr>
</table>

在番剧卡片的「更多」菜单里选「用静音小窗播放」，或在播放器中按 `Ctrl + P` 切换。双击小窗即可暂停并隐藏。详见[小窗操作](USAGE.md#摸鱼小窗)。

## 第一次使用

1. **导入文件夹**　拖入自己的视频目录。文件名如 `风从海岸来 S01E06.mkv` 有助于识别季度与集数。
2. **确认剧集**　点开海报，在「文件与版本」里检查归属。同一集有多个版本时可以指定偏好。
3. **开始播放**　按空格暂停，按 `S` 开关字幕，按 `,` 或 `.` 逐帧查看。已压进画面的字幕无法从截图中移除。

## 获取与构建

当前源码对应 Windows x64 的 0.2.19 候选版本。安装包和便携包使用同一个程序，内含项目从源码编译的 mpv 和 FFmpeg。安装微软 [.NET 10 桌面运行时 x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0) 后，首次打开视频就可以离线播放。

程序内置开源的[思源黑体](licenses/SourceHanSans-OFL.txt)，无需联网。也可在安装向导或「设置 → 关于」同意[小米许可](https://hyperos.mi.com/font/download)后下载 MiSans。网络暂时不可用时先使用思源黑体，下载成功后自动切换。

0.2.19 尚未发布，公开下载见 [GitHub Releases](https://github.com/Cyrainbow/YumeCream/releases)。参与开发请按[开发指南](DEVELOPMENT.md)准备工具，在完整克隆中用 PowerShell 7 执行 `./build/StartDev.ps1 -InstallGuard`。开发副本使用独立片库，首次编译播放库需要时间。

以下命令用于本地制作安装包和便携包。额外工具和源码归档要求见[打包说明](packaging/README.md)。

~~~powershell
./build/get-mpv.ps1
./build/PrepareNsis.ps1
./build/Release.ps1 -OutputDir artifacts/Release
~~~

[打包说明](packaging/README.md) · [发布说明](docs/RELEASE.md)

## 数据留在自己手里

软件不提供视频源，也不上传本地视频。Bangumi 查询为可选功能，联网时会发送所需的片名、条目编号或筛选条件。断网时可继续使用自己的片库。

切换版本或换机前，请在「设置 → 数据与备份」创建完整备份。备份不含视频，且未经加密，可能包含本机路径、评论、封面和截图。分享片单请使用专用导出功能。

## 参与项目

自有代码采用 [GPL-3.0-only](LICENSE)。第三方组件、字体和在线资料各自适用原有许可。源码仓库不含字体二进制文件、播放 DLL 和个人片库。

[贡献指南](CONTRIBUTING.md) · [更新记录](CHANGELOG.md) · [第三方声明](THIRD-PARTY.md) · [分发核验](LICENSE-AUDIT.md)
