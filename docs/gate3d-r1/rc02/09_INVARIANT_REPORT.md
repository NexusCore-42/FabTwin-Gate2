# 09 制造不变量

保留原 16 项，scripts/Check-EquipmentEvidence.mjs 检查正例及独立变异副本，见 S/evidence/checks.json。原 INV-R1-01 至 08 分别由实例版本、新旧入口、生产资格、有效未来推进、拒绝前后快照、历史 proof、历史只读、候选摘要检查承接，映射见上一级 12_INVARIANT_REPORT.md。检查范围包含在线检查、真实命令、边界抽样和独立反例，不能等同于每次提交均执行全部故障注入。

|INV-RC02|定义与检查点|正例 / 反例和失败信号|证据|
|---|---|---|---|
|01|物理地址实际存在，ChamberEvidence|valid / 越界、错误归属，InvalidSlot 或地址未登记|S/chamber.log、S/results.trx|
|02|同址独占，ChamberEvidence|不同设备同名资源 / duplicate，DuplicateOccupancy|S/results.trx|
|03|容量不可超限，ChamberEvidence、既有 Material 与 Fleet|batch / capacity，拒绝任一容量或地址冲突|S/results.trx|
|04|加工集合与实际占用一致，ChamberEvidence 与 RecoveryBlock|合法集合 / missing、extra、重复标识，清单不匹配|S/results.trx|
|05|证据矛盾禁止恢复，RejectUnsafeUnlock|原载具可解释的空槽 / wrong-carrier、unknown-result，Engineering review required|S/chamber.log、S/e10.log|
|06|拒绝无制造副作用，恢复处理器与 HTTP|有效版本恢复 / 过期返回 409，提交仍为 #165，草稿非空即断言失败|edge.json、S/entries.json、S/results.trx|
|07|无依赖冲突的生产可推进，ProductionStateClassifier|PS-17 另一批独立完成 / PS-11 封闭环不能误报推进，状态或计数断言失败|S/classification-rc02.json、S/results.trx|
|08|场景隔离，cross-tool 与 scene-isolation|真实持片 / 空设备必须清空，身份、晶圆集合、可见性或姿态断言失败|S/cross/views.json、S/isolation.log|

新增腔室门禁针对已建模的加工与恢复动作。它没有替代全局 Material 对其他位置的权威检查。
