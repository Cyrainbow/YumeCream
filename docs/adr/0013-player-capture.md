# 0013 · 普通播放器的取帧、截图与观看计时

**已采纳。** 本次在普通播放器内部落实 [Architecture v1.2](../../ARCHITECTURE.md) 及[决策 0006](0006-capture-editing.md)、[0011](0011-shell-modules.md) 和 [0012](0012-module-permissions.md)。沿用现有模块间的写入责任、数据库和进程协议。

## 背景

原来的截图与预览是 PlayerWindow 的两个分部。保存文件和处理登记失败可以直接读到当前剧集、播放时钟与浮层控件。异步定位、隐私确认和缩略图加载可能跨过切集、交接或关窗。预览若使用普通暂停和继续命令，还会产生额外的播放报告。

## 决策与取舍

- 普通播放器持有解码器、媒体读取句柄、播放会话、集生命周期和偏好。它把当下的 PlayerItem、该次加载的取消令牌、定位是否结束和同步取帧操作组成 CaptureSource。仅在所有者线程调用 FrameCapture，双图期间临时改变的暂停、字幕可见性和位置由它恢复。
- [CaptureSession](../../src/Playback/Capture/CaptureSession.cs) 串行处理请求和私密确认，定位等待最多约 1.8 秒。切集、交接、失败和关窗取消等待。同步编码不跨线程强行中断。已经发布的原图由宿主核验来源，未登记路径在当前窗口内保留，允许换集后重试。关闭窗口不会删除已经发布的图片，也不将待重试列表持久化。
- [CaptureFiles](../../src/Playback/Capture/CaptureFiles.cs) 管理暂存文件，在目标目录内移动且不覆盖同名文件。只有取帧方确认第一张完整后，第二张失败才允许发布第一张。复制只使用单张临时图片。另存仍由 CaptureExport 处理。
- [CapturePreview](../../src/Playback/Capture/CapturePreview.cs) 只保存当前选择、当前预览的收藏显示及一次性恢复意图。[PlayerCaptureUi](../../src/Playback/PlayerCaptureUi.cs) 绑定按钮、管理焦点、缩略图、计时器与剪贴板，关闭时退订。控件和文件对话框始终留在适配器。FrameImage 为时间轴与截图预览共用的只读图像入口。
- [PlaybackTimeline](../../src/Playback/PlayerState/PlaybackTimeline.cs) 和 [FrameInspection](../../src/Playback/PlayerState/FrameInspection.cs) 处理定位、临时看帧、采样与续播点。查看截图冻结计时，关闭时只扣除预览时间。逐帧引起的定位与片尾信号不产生正常进度。只有恢复播放或主动跳转才采用新的位置。
- 宿主继续经 CaptureRegistry 校验来源，交给 GalleryArchive 登记或收藏。只有 WatchRecorder 负责正常观看记账。截图核心没有窗口、片库实例或播放内核的依赖。截图预览与图库共享现有导出能力，后续编辑功能应单独管理其预览状态。

## 验证与重评

[测试清单](../../TESTING.md#普通播放器与截图)区分纯规则、真实文件、解码器和窗口行为。架构检查阻止跨模块分部、反向调用窗口、从截图核心访问 SQLite、解码器、图库或修改观看进度。回调的实际执行顺序仍需行为测试。

若将来需要后台编码或跨窗口重试，应先确定媒体所有权、取消边界与隐私策略。回退时一起还原播放器接线、规则、编译清单和测试，不迁移片库，不回收磁盘图片。
