# 不变量与证据

```mermaid
flowchart LR
 Journal --> Reducer --> Gate3bAudit
 Journal --> RawHashAndMovementScan
 StudioProjection --> RawHashAndMovementScan
 Gate3bAudit --> Reports
 Reports --> ByteComparison
```

|编号|检查与证据|
|---|---|
|R01–03|FleetReadiness 的身份、唯一位置和保管权检查。独立 JS 扫描重新按移动事实核对来源、目标和批后唯一性|
|R04–05|FleetReadiness 逐批核对节点、轨段、控制区、预约、车辆及载货|
|R06–08|Gate3bAudit 核对批次、作业成员、加工记录与访问结算。独立脚本拒绝重复结算 ID|
|R09–10|HostBoundaryTests 的迟到、伪造完成证据及 Host 收据检查。尚缺统一的端口与报警新鲜度负例|
|R11|故障原因、执行版本与查询结果决定允许动作。统一人工授权链未覆盖|
|R12|ProductionCheckpointTests 和六批日志字节一致性|
|R13|独立进程重放后比较 StateHash、CheckpointHash 和领域报告|
|R14|verify-production-projection.mjs 从完整日志核对位置、提交坐标和报告摘要。trace.test.mjs 检测删改轨迹|
|R15|过期加工完成计时器、迟到响应和旧观测由版本与事务终态阻止|

独立扫描不调用领域判定函数。摘要仅说明数据链内部一致，不能证明来源签名或现场真实性。
