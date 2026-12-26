# 界面字体

在「设置 → 关于」可查看当前界面的主字体。两种构建都保留普通标签 2 倍、大标题 4 倍超采样。图标使用 Windows 符号字体，用户字幕由播放器单独处理。

安装版、便携版和自编内核测试版都默认内嵌 MiSans，无需向 Windows 安装字体，首次启动也无需下载字体。

## 开发者选项，使用本机字体

打包使用 `./build/Release.ps1 -Lean -OutputDir artifacts/Lean`。该选项也将 .NET 桌面运行时留给用户自行安装。

在项目根目录执行 `dotnet build src/AnimeDesk.csproj -c Release -p:UseMiSans=false`。无需运行字体下载脚本。即使本目录已有 TTF，构建也不会嵌入这些文件。再次构建或执行 `dotnet publish` 时请保留同一参数。

程序按名称查找本机安装的小米 MiSans，核对下表三个字重和常用中文字形。若缺少所需字重或字形，则依次尝试 Microsoft YaHei UI、Microsoft YaHei、Microsoft JhengHei UI 和 Yu Gothic UI，使用常规与粗体。最后使用 Segoe UI，由 Windows 为缺少的字形选择回退字体。程序不会下载、复制或安装系统字体。可用 `pwsh -File tests/RunDpiChecks.ps1 -SystemFonts` 在无 TTF 的临时源码目录中检查离屏绘制。

## 默认构建使用内嵌 MiSans

原始字体从[小米官方下载页](https://hyperos.mi.com/font/zh/download/)所提供的 [MiSans.zip](https://hyperos.mi.com/font-download/MiSans.zip) 获取。请先阅读[知识产权许可协议](https://hyperos.mi.com/font-download/MiSans字体知识产权许可协议.pdf)和[嵌入使用说明](https://hyperos.mi.com/font/zh/faq)。仅以应用内资源使用原版 TTF，未改造字形、裁剪或转码。字体不单独分发，不纳入项目开源许可。

1. 在项目根目录执行 `pwsh -File build/get-misans.ps1`。脚本只向项目私有目录写入文件，不安装系统字体。
2. 离线时可用 `pwsh -File build/get-misans.ps1 -Archive <小米官方下载的压缩包路径>`。脚本核对每个原始文件的 SHA-256，遇到版本变化将停止。
3. 执行 `dotnet build src/AnimeDesk.csproj -c Release`。`UiFonts.props` 仅列入下表三个文件，嵌入路径为 `./Fonts/#MiSans`。项目 Git 忽略原始 TTF，打包源码也不会收录它们。

## 版本 4.009

| 文件 | 在应用中的用途 | 原始字重值 | SHA-256 |
|---|---|---|---|
| MiSans-Regular.ttf | 正文和输入 | 330 | `9C120F0A849BC0AA5048DAAE2A3C0F6EECD828B5B33FCE682A9622833F5FEEA6` |
| MiSans-Demibold.ttf | 小标题、重点和选中项 | 450 | `209BC982DDA59DC05F6DDA1C6145B91DEA8FD24A28F903FE7F009313B06DC8E3` |
| MiSans-Semibold.ttf | 主标题 | 520 | `77C23F31AE124867778344970155A0C8D34A89897DEDAAB81AEEE82FF00A4CE6` |

WPF 请求默认的 400 会选到 Demibold。程序使用字体文件内的真实权重。测试读取每个绘制字形对应的资源、权重、合成标记和像素比例。
