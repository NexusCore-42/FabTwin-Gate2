# 05 保管与预约

|问题|实际路径|故障态补证|
|---|---|---|
|D01|B，EquipmentTests.CompetingPickAndInvalidReleaseCannotStealPausedTransfer 检查竞争取片及错误释放|独占位置及末端持片另见 checks.json|
|D07|B，不允许非法解除有效预约|C，缺失、过期、错误所有者等隔离读视图进入真实恢复处理器|
|D08|A，ProductionR1 对暂停中的设备发运输命令，400 后保管不变|C，原 FOUP 已不在位的读取证据拒绝恢复|
|E10|B，正常恢复及拒绝不合法命令|C，LiveOperationsTests.RecoveryRequiresPhysicalEvidence 注入不充分证据，拒绝恢复|

A 为服务，B 为领域命令和真实账本，C 为隔离异常快照，D 为纯函数或投影。C 不证明在线可制造这种非法状态。没有新增篡改接口。恢复门禁核对载具、作业及加工清单、阶段位置、末端、目标与预约。未建立强制救援和自动补账。
