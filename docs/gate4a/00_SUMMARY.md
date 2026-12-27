# FabTwin Gate 4A 候选

第一轮独立审查后，已补充 Compare 预置起点及候选需求统计说明。当前工作树等待第二轮复审。新清单见 artifacts/gate4a/review-01/candidate-manifest.json。

**PASS WITH KNOWN LIMITATIONS，建议交独立审查。** 基准为 9ed4ad3 加当前工作树。不要仅检出 HEAD 进行验收。未提交、未推送。

打开 Live Studio，选择 Scheduling Lab 和 FIFO，创建、运行并打开生产调度。建议优先查看 WIP、派工决策和策略对比。第二个场景 Fab Production Mix 支持重入和同载具晶圆组批。旧场景仍走原 FIFO 入口。

完成五种 RTD、WIP、访问级 CQT、实际配方准备、晶圆组批、调度解释、生产 KPI 和独立实验。未开发下一阶段。

边界包括单载具批次、固定设备配方准备时间、创建会话时选策略、超时 Hold 后保留待处置状态。未引入跨批拼炉、超时返工审批或在线变更策略。历史性能债 RC02-013 保持开放。

[操作指南](02_USER_GUIDE.md) · [设计及指标](01_DESIGN.md) · [复验记录](03_ACCEPTANCE.md) · [结果](acceptance.json)
