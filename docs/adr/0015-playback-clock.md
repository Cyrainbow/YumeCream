# 0015 · 普通播放与小窗宿主的连续播放计时

**已采纳。** 在 [Architecture v1.2](../../ARCHITECTURE.md) 下补充[静音小窗](0004-silent-mini.md)和[普通播放器](0013-player-capture.md)的计时约定。

## 背景

解码器按帧给出位置。连续播放时，一次采样可能略慢于时钟，下一次又追上。每段分别取实际经过时间与视频位移折算时间的较小值，会反复丢掉这部分时长。普通播放和小窗宿主都有这个问题。

## 决策与取舍

- [PlaybackTimeline](../../src/Playback/PlayerState/PlaybackTimeline.cs) 和 [MiniTimeline](../../src/PlaybackHost/MiniTimeline.cs) 分别持有 [PlaybackClock](../../src/Playback/PlayerState/PlaybackClock.cs)。计时规则只接收秒数和倍速，独立于窗口、片库和解码器。宿主不获得普通播放器的定位、逐帧或控件访问权限。
- 只在连续、同速播放时保留有上限的时间差。总记账时长同时受真实经过时间和按倍速折算的视频推进时间限制。停滞、跳转、暂停恢复、换速、切集和交接不能继承此前的时间差。没有连续证据的间隔允许少计。
- [WatchRecorder](../../src/PlaybackHost/WatchRecorder.cs) 继续校验归属并提交进度。[Watch](../../src/Library/Watch.cs) 按原有轮次和手动状态处理自动标记，只有一分钟门槛允许纳秒级浮点误差。历史原值和既有档案不回填。小窗协议、静音保护和数据库格式不变。

## 验证与重评

按[测试清单](../../TESTING.md)核对模拟时钟、实播及架构正反例。将来更改支持倍速、上报频率或播放时间来源时，复查连续条件和误差上限。回退时同时还原两侧时间线、时钟调用及[方向表](../../build/Architecture/Checks.cs)，无需迁移资料。
