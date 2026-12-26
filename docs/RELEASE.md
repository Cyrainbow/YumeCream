# YumeCream 0.2.12 · Windows 本地番剧库

把文件夹拖入 YumeCream，按季度整理剧集，从上次停下的位置继续看。观看记录、评分、长评和收藏都留在本机。

## 本次更新

- Windows 安装版和便携版采用独立的 Public 包。配置完成后，播放、字幕、逐帧截图和进度记录都能离线使用。
- 安装时可以选择从小米官网下载 MiSans，也可稍后在「设置 → 关于」更换。跳过后直接使用系统字体。
- 首次播放可选择从 GitHub 获取播放组件或导入本机文件。下载可取消，文件校验通过后才启用。

## 下载与使用

1. 使用 Windows x64，先安装微软 [.NET 10 桌面运行时 x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。
2. 选择 `YumeCream-0.2.12-Public-Setup.exe` 安装，或把 `YumeCream-0.2.12-Public-Portable.zip` 解压到新的可写目录，保留 `portable.flag`。安装程序未签名，请核对 SHA256SUMS.txt。
3. 在安装时或首次播放时配置内置播放器。联网方式由用户从 [mpv 官网列出的第三方提供方](https://mpv.io/installation/)获取组件。离线可导入[上游版本](https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/20261210)的 `mpv-dev-x86_64-20261210-git-afd386480c.7z` 或支持的本机自编组件。

## 从旧版升级

先在「设置 → 数据与备份」创建完整备份，另行保管视频。用过自带播放组件的安装版，请退出托盘程序、卸载旧版再安装新版，卸载保留资料。便携版请使用新目录并恢复备份。字体和播放组件需在新电脑上单独配置。

项目源码与数据库依赖源码分别见同版 Source.zip 和 DatabaseSources.zip。程序不提供视频源，也不上传视频。
