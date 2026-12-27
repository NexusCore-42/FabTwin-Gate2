# 关闭登记

下表前五项 P1，分别对应 ClusterRecoveryEvidenceTests.cs 的 GateAudit 同名参数。真实会话注入故障并确认，派生 EvidenceView 再调用生产处理器。预期均为拒绝、保留故障、无业务事实和新任务。C 级红证为 B/independent-red.trx 对应参数，绿证为 S/results.trx 对应参数。原始合法三个窗口及缺预约、错阶段两个拒绝对照均通过。修复位于 src/FabTwin.Equipment/ClusterEvidence.cs，由 FaultPolicy.cs 的 RecoveryBlock 接入。

|ID|发现与复现|修复前|根因与修复函数|回归与结论|剩余边界|
|---|---|---|---|---|---|
|D2-01|foreign-source，131 µs 两份源同指 etch-b|安排 complete-transfer|仅两记录互比。PhysicalAddress、TransferEvidence 独立重建边|拓扑通过 CLOSED|当前路线|
|D2-02|align-buffer，84 µs 两份位置同改 Buffer|安排 advance-job|未绑定模块。StageEvidence 绑定工序和资源|驻留通过 CLOSED|固定对准位|
|D2-03a|wrong-dwell，114 µs 清阶段暂停位|清故障无续调|未核冻结证据。CapturePause、PauseError 对照阶段与工时|恢复通过 CLOSED|旧快照需重核|
|D2-03b|unpaused-only，131 µs 清转移暂停位|清故障无续调|把标志当活动范围。PauseError 对照实际活动|恢复通过 CLOSED|当前单活动|
|D2-03c|lost-pause，131 µs 再删预约|仍清故障|按暂停位过滤。InFlightCustody 前置，返回 RESERVATION_MISSING|复合错误通过 CLOSED|未模拟实机丢片|
|D2-04|按本轮九窗口腔室覆盖登记，原审查未单列该 ID 定义|独立九例已通过，无红证|缺永久覆盖。ClusterTests.cs 的 ChamberAudit 和 VerifyWindow 保留原槽、冻结和恢复断言|B 级 S/results.trx 九例通过 CLOSED（覆盖项）|单锁室|
|RC02-013 P2|六批深历史四轮延迟|原四轮两轮达标|波动根因待定，未修改历史索引。目标见 17|历史数据见前轮，当前无六批性能绿证 OPEN|本次仅小样本 A 级 S/small/result.json|
