# 13 问题关闭登记

证据等级见 05。仅将有对应证据的范围列为关闭。表中“缺验证”表示未证明旧实现有业务错误。

|ID|严重度|问题|原复现|根因|文件|修改|测试|实测|剩余风险|状态|
|---|---|---|---|---|---|---|---|---|---|---|
|G3DR1-P0-001|P0|旧恢复入口|两种旧入口均误放行|只查原因|LiveOperations、LiveSession、FaultPolicy、EquipmentResources|双层实例校验|RecoveryR1、AB、BA|旧实例 409，false 400|本地操作者非认证账号|CLOSED|
|G3DR1-P1-002|P1|Created 误判|85 µs 部分运行|未投片参与计算|ProductionStateClassifier|按资格和有效命令|ProductionR1、InterlocksR1|85 µs 即恢复等待|组合覆盖见 04|CLOSED|
|G3DR1-P1-003|P1|双重声明|缺命令验证|证据层次不足|EquipmentTests|竞争命令|CompetingPickAndInvalidRelease|拒绝，原持有方保留|限串行|CLOSED|
|G3DR1-P1-004|P1|预约失效|缺恢复验证|需核对目的地|FaultPolicy|候选态门禁|真实拒绝及 C 级异常|阻止推进|不能合法在线破坏账本|CLOSED|
|G3DR1-P1-005|P1|FOUP 离位|缺恢复验证|需核对在位身份|FaultPolicy|核对载具和清单|ProductionR1、RecoveryRequiresPhysicalEvidence|阻止提货和无证恢复|真实丢失为隔离构造|CLOSED|
|G3DR1-P1-006|P1|重复通知|普通消息不足|未考察结算后再送|EapModule、HostBoundaryTests|追加延迟报告|终态投递|未重复加工|行为级传输|CLOSED|
|G3DR1-P1-007|P1|证据不足|缺异常矩阵|互锁与证据需分开|FaultPolicy|预览解锁并核对|8 种隔离证据|已测均拒绝|缺 E10 全组合，见 14|PARTIALLY CLOSED|
|G3DR1-P1-008|P1|历史性能|前缀线性回放|每次重放|HistoryIndex|稀疏锚点|HistoryR1|见 08|冷建与磁盘配额|CLOSED|
|G3DR1-P1-009|P1|六批旧版本|缺当前证据|基线变化|Inspect-Six、Compare-Six|独立候选重跑|六批及 CLI|见 11|长任务成本|CLOSED|
|G3DR1-P2-010|P2|活动刷新|覆盖不足|游标不保留|useSession|会话游标|gate3d、fault-center、scene-isolation|七类刷新取样|非任意时序|CLOSED|
|G3DR1-P2-011|P2|卸载渲染|未完全卸载|缺卸载开关|LiveStudio|条件挂载|四种浏览器与 CLI|日志一致|未测试硬件丢失|CLOSED|
|G3DR1-P2-012|P2|遮挡|覆盖不足|视口组合多|live-browser 等|扩展实测|五档桌面|核心操作通过|长文本未穷举|PARTIALLY CLOSED|
|G3DR1-P1-013|P1|网格真实性|仅 DOM 证据|未读取 Mesh|ToolInterior|只读世界变换|9 帧及停驻|已测槽位一致|未逐设备自动核验全部变换|PARTIALLY CLOSED|
