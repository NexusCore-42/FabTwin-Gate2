# 问题登记

原始文件均在 R/baseline 下，定位以方法名为准。ID 前缀 G3DR。

| ID | 问题 | 严重程度 | 原始代码证据 | 复现步骤 | 根因 | 修改方案 | 修改文件 | 测试证据 | 当前状态 |
|---|---|---|---|---|---|---|---|---|---|
|001|双故障无法解除|P0|Operations.Inspector、LiveOperations.Build|85 µs 注入 A/B 后直接恢复|缺选择器|实例 ID 和版本，逐项确认|FaultPolicy.cs、EquipmentModels.cs、EquipmentReducer.cs、LiveOperations.cs、FaultCenter.tsx|red-api.log、ui-5、final/fault-results.json|实测闭环|
|002|暂停仍显示生产中|P1|LiveSession.Classify|同上|耗尽才检查，Tick 覆盖|关联当前工序并展示阻塞|LiveSession.cs|final/fault-results.json|部分，混合等待未穷举|
|003|故障消除后重启边界|P0|EquipmentResources.ChangeFault|暂停后转 Local 或 Abort|解除时缺门禁和责任|核验地点、作业、互锁和剩余量|EquipmentModule.cs、EquipmentResources.cs、EquipmentJobs.cs、FaultPolicy.cs|final.trx 组合与终止用例|已测路径关闭，工程隔离需人工处理|
|004|内部模块不能独立选择|P1|ToolInterior、project|点 ll|选中父设备|独立键与槽位证据|project.ts、ToolInterior.tsx、Operations.tsx、FaultCenter.tsx|red-ui.log、ui-5|部分，槽位非独立树节点|
|005|运动提交开销|P2|ScheduleTransferFinish|统计 before.jsonl|固定上限 20|配置 1 至 20|EquipmentModels.cs、EquipmentResources.cs、Program.cs、gate3dr_compact.yaml|perf2/measure.json|降低可选采样，仍有提交|
|006|适用范围不明|P2|ToolInterior|打开内部视图|示意模型易被误解|标明简化假设|ToolInterior.tsx、language.tsx|ui-5|已标注|
|007|投影错位风险|P1|ToolInterior.pose|运动证据不全、跳历史|静止示意和加载间隙|端点缺失不画持片，加载时隔离|LiveStudio.tsx、ToolInterior.tsx|ui-5、recovery4|部分|
|008|旧 3C 风险|P1|Gate3bAudit.AuthorityChanged|42 µs 暂停保存后恢复|反序列化引用不等|结构比对并加篡改反例|Gate3bAudit.cs、LiveOperationsTests.cs、Check-EquipmentEvidence.mjs|recheck-unit.log、recovery4|误报关闭，旧门禁未整体重签|
