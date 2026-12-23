# 03 E10 恢复证据分级

A 为 HTTP 真实会话，B 为真实领域命令和归约，C 为隔离状态或视图，D 为纯投影。证据等级按注入方式记录。C 使用实际恢复处理器，不能替代在线注入证明。

|风险|证据和动作|结果与边界|
|---|---|---|
|原载具身份|B/C · wrong-carrier，原设备端口与当前载具相冲突|拒绝向另一 FOUP 归槽，保留原访问责任|
|Slot Map|B/C · slot-map、unexpected-slot、missing-slot 及正常取片归槽|按原清单、已核验图、当前槽和在途持片解释合法空位，多片少片或身份错误拒绝|
|Host 滞后|B · HostBoundaryTests，A · AdmissionRC02 混合场景|超时后保留真实物料，旧观测不回写物料。人工授权查询原作业后按证据结算|
|终止 CJ|B/C · terminated 与已有中止用例|不重启终止作业，既有加工事实保留|
|结果不确定|C · unknown-result、missing-result，B · 部分加工中止|Interrupted 或加工清单与 runs 不一致导致工程复核。未知不能作为完成或自动重工依据|
|旧证据回归|B/C · 原 HostBoundary、LiveOperations 与物料预约用例|继续覆盖缺失 Carrier、Wafer、失效预约、版本、Owner、末端与离港冲突|
|实例与入口|A · RecoveryR1、InterlocksR1、FaultChecks，B/C · chamber-recover 等|旧版本及同原因旧实例不得清除当前故障，双故障期间保留暂停|

证据为 S/results.trx、S/e10.log（77 项）、S/chamber.log、S/entries.json 及 edge.json。未新增任意修改 Material 的操作。当前没有单独持久化 Unknown 枚举，采用中断和证据不一致拒绝。无法命名的不确定结果必须保留工程复核，不能据此声称所有异常都具有自动修复路径。
