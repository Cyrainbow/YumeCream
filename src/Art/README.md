# 应用图标

[YumeCream-A4.png](YumeCream-A4.png) 是选定的 1254 × 1254 透明原稿「柔卷」。在项目根目录使用 PowerShell 7 运行 `pwsh -STA -File build/icon.ps1` 即可生成 [YumeCream.ico](YumeCream.ico)。该脚本独立从原稿生成每个尺寸，预乘透明度后用 Lanczos 滤波，避免多次缩放损失细节。

ICO 同时编入 Windows 可执行文件和 WPF 资源。窗口使用同一个多帧解码器，托盘按任务栏 DPI 选取小图标。空库首页与设置的「关于」使用最大图层。打包时自动从原稿生成向导图，核对 ICO 后用于安装和卸载。运行 `tests/IconChecks.ps1` 可以独立验证各档原生资源。

图标由项目设计过程中的生成原稿制成。保留原始 PNG 中的来源声明。应用名和图标不代表对衍生版本的背书。
