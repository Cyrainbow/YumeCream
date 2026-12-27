# 界面字体

在「设置 → 关于」可查看当前界面的主字体。所有构建均保留普通标签 2 倍、大标题 4 倍超采样。图标使用 Windows 符号字体，用户字幕由播放器单独处理。

## 默认思源黑体

使用 Adobe 官方发布的 [Source Han Sans CN 2.005R](https://github.com/adobe-fonts/source-han-sans/tree/2.005R/SubsetOTF/CN)。原版 Regular、Medium、Bold 的字重分别为 400、500、700。应用内嵌原始文件并随附 [OFL 1.1](../../licenses/SourceHanSans-OFL.txt)。源码仓库只保留许可、来源和校验值。

在项目根运行 `./build/PrepareFonts.ps1`。该脚本仅在缺少文件时从 Adobe 官方仓库取回并核验三个 OTF，已有文件不符时会停止。离线构建可从官方发布包取得上述文件放在本目录，再执行 `./build/PrepareFonts.ps1 -Offline`。MSBuild 通过 `UiFonts.props` 显式列出三个资源。构建后另行核验程序集内的资源名和原始字节。

## 可选 MiSans

用户同意后从[小米官方](https://hyperos.mi.com/font/download)下载，或本地导入。程序在用户私有目录中核对协议、文件长度和哈希，不安装到系统。临时故障按 30 分钟、2 小时和 12 小时退避。完全离线、取消或校验失败时停止联网。授权只对当前 Windows 用户、字体版本和许可哈希生效，记录不进片库备份。

静态文字按字形、像素比例和采样倍率缓存。切换字体会更新 WPF 字体与字重资源并清空字形缓存，保留已打开窗口和正在编辑的文字。

## 验证本机导入和恢复

在项目根目录准备好依赖后，执行下列命令。测试仅写入隔离目录。

~~~powershell
./tests/RunDpiChecks.ps1
./tests/RunDpiChecks.ps1 -LocalMiSansArchive <官方压缩包路径>
~~~

第一组验证无字体包时的行为和无效输入保护。第二组在验证目录导入原包，检查多个 DPI、字体来源和字重，再恢复到系统字体。两组均不修改 Windows 字体安装目录。

## 版本 4.009

| 文件 | 在应用中的用途 | 原始字重值 | SHA-256 |
|---|---|---|---|
| MiSans-Regular.ttf | 正文和输入 | 330 | `9C120F0A849BC0AA5048DAAE2A3C0F6EECD828B5B33FCE682A9622833F5FEEA6` |
| MiSans-Demibold.ttf | 小标题、重点和选中项 | 450 | `209BC982DDA59DC05F6DDA1C6145B91DEA8FD24A28F903FE7F009313B06DC8E3` |
| MiSans-Semibold.ttf | 主标题 | 520 | `77C23F31AE124867778344970155A0C8D34A89897DEDAAB81AEEE82FF00A4CE6` |

WPF 请求默认的 400 会选到 Demibold。程序使用字体文件内的真实权重。测试读取每个绘制字形对应的资源、权重、合成标记和像素比例。
