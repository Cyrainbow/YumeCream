# 0014 · Bangumi 页面会话与资料任务的归属

**已采纳。** 在 [Architecture v1.2](../../ARCHITECTURE.md) 下落实[局部提交](0009-local-commits-and-boundaries.md)和[按实际依赖授权](0012-module-permissions.md)。沿用现有工程、档案与缓存格式。

## 背景

手动匹配与发现的界面原本共用资料任务的全局停止入口。关闭匹配窗口可能丢掉等待执行的导入补全。翻页、改搜和切换后回到同一个标签时，即使查询文字相同，旧请求也已失去更新界面的资格。

## 决策与取舍

- [MetadataHub](../../src/Metadata/MetadataHub.cs) 组装独立视图和会话，管理小时定时器与整份档案的结束。界面保留控件、布局、焦点和事件。卸载时撤掉页面对共享任务的订阅，关闭或离开时撤销所属请求。
- [手动匹配](../../src/Metadata/Matching/ManualMatch.cs)管理输入、候选、前作提示、预览及确认。复用既有查找、续作和字段合并规则。确认取回详情后重验目标、候选编号及重复绑定。新输入使旧选择和旧确认失效。一次只等自己的上一轮取消完成。
- [发现](../../src/Metadata/Discovery/DiscoverySession.cs)按[查询快照](../../src/Metadata/Discovery/DiscoveryQuery.cs)读取缓存和刷新，成功后才提交新页码。放送、排行、分类仍读原缓存键，关键词仅在内存缓存。离页后拒收迟到的内容与封面。资料详情的[人物与关联请求](../../src/Metadata/SeasonInfoSession.cs)遵循同一归属规则。
- 每个临时界面持有自己的 [MetadataRequest](../../src/Metadata/MetadataRequest.cs)。[MetadataJobs](../../src/Metadata/MetadataJobs.cs)只运行一个工作，关联令牌仅取消当前界面的工作。繁忙时其他调用仍按既有规则等待导入或提示稍后操作。明确的全局停止、连接切换、隐私与退出保留取消排队任务的能力。偏好对象被替换后旧任务不得向新档案发布结果或写冷却时间。
- 导入、启动检查、已确认批次和连接测试由档案持有。预览过期直接提示，不能按成功联网清除冷却。发送、去重和限流仍经 BangumiCatalog 与 BangumiClient。资料、想看和手改还原都通过 [MetadataWriter](../../src/Metadata/MetadataWriter.cs) 原有提交与回滚路径。选择要还原的字段只更新本地草稿。
- 依赖方向为 `metadata-ui → metadata-match / metadata-discovery → metadata / model`。两个会话之间不能相互访问。界面仍可读取展示模型、调用资料协调和使用设计与视图组件。收回界面对网络模块的直接引用。会话不能操作 WPF、SQLite、直接 HTTP 或修改档案模型。

## 验证与重评

按[测试清单](../../TESTING.md)运行独立资料、架构、界面和恢复检查。静态检查限制直接调用与写入，异步顺序、重入、取消与缓存由模拟传输和交互测试覆盖。若后续允许多个资料请求并行，须先重新审查队列、归属、冷却和写入顺序。回退时将组装、会话、测试与权限表一起还原，保留用户资料与原缓存，无需数据库迁移。
