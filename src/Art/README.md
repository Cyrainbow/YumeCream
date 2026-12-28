# 应用图标

[YumeCream-Cloud01.png](YumeCream-Cloud01.png) 是 448 × 448 的透明母版「奶油云朵 01」。在项目根目录使用 PowerShell 7 运行 `pwsh -STA -File build/icon.ps1` 即可生成 [YumeCream.ico](YumeCream.ico)。该脚本独立从母版生成 16 至 256 像素共 20 个尺寸，预乘透明度后用 Lanczos 滤波，避免多次缩放损失细节。

ICO 同时编入 Windows 可执行文件和 WPF 资源。窗口使用同一个多帧解码器，托盘按任务栏 DPI 选取小图标。空库首页与设置的「关于」使用最大图层。打包时自动从原稿生成向导图，核对 ICO 后用于安装和卸载。运行 `tests/IconChecks.ps1` 可以独立验证各档原生资源。

图标取自本项目使用 OpenAI 图像工具生成的六款设计稿中的 01。母版保留选定图案和深夜蓝底板的原始像素，使用图像工具生成的透明蒙版分离外沿，去除背景、投影和编号。应用名和图标不代表对衍生版本的背书。
