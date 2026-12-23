# 10 问题关闭登记

原始状态以 RC01 审查和实际红测为准。除 001 和 002 外，没有红测的项目按覆盖缺口或验证任务记录。等级见 03，S 见 01。

|RC02|级别与原状|复现与原因|改动文件及方法|实际结果与证据|残余风险|状态|
|---|---|---|---|---|---|---|
|001|P1 阻塞，已复现|容量 1 改槽 2，旧归属判断忽略槽号|FaultPolicy.cs 按实际定义验证范围和登记|C · slot-2 从错误放行到拒绝，permanent-red.log / S/chamber.log|损坏视图不在线生成|CLOSED|
|002|P1 阻塞，已复现|复制同槽占用，旧逻辑未聚合全体|FaultPolicy.cs 按槽判重|C · duplicate 从放行到拒绝，同上|不模拟传感器物理失效|CLOSED|
|003|P1 阻塞，防御覆盖缺口|增减清单或重复 ID，逐片检查不足|FaultPolicy.cs、EquipmentResources.cs 比较集合和独占|B/C · 额外、缺失均拒绝，合法多槽通过，S/results.trx|多臂待建模|CLOSED|
|004|P1 验证，组合缺失|同端口换载具、缺片和额外槽|FaultPolicy.cs 核验载具与合法在途空槽|B/C · wrong-carrier、slot-map 等拒绝，S/chamber.log|依赖当前 Manifest|CLOSED|
|005|P1 验证，旧观测|超时后回送过期证据|HostBoundaryTests.cs、AdmissionRC02.mjs 核对 Hold、授权和原作业|A/B · 无重结算，S/e10.log、S/classification-rc02.json|未接真实网络|CLOSED|
|006|P1 验证，终止后恢复|替换 CJ 状态后请求恢复|FaultPolicy.cs 与 ChamberRecoveryTests.cs 验证状态|B/C · terminated 拒绝，S/results.trx|未做实机中止|CLOSED|
|007|P1 验证，结果缺失|中断或加工记录矛盾|FaultPolicy.cs 核对 runs 与处理结果|B/C · unknown-result、missing-result 禁止继续，S/results.trx|独立 Unknown 码待补|CLOSED|
|008|P1 验证，正常争用|同设备第二批等待|AdmissionRC02.mjs 等资源释放|A · 两批完成，S/admission.log|有限规模|CLOSED|
|009|P1 验证，物流闭环|受限节点循环，空 MES 可能掩盖|ProductionStateClassifier.cs、FleetReadinessTests.cs 复用闭环判定|B/C · 容量及未来释放对照，S/results.trx|非一般死锁证明|CLOSED|
|010|P1 验证，混合生产|人工案例与另一台加工并存|gate3dr1_mixed.yaml、AdmissionRC02.mjs、LiveStudio.tsx|A · 另一批先完成，授权后案例关闭，S/classification-rc02.json|两设备样本|CLOSED|
|011|P1 验证，场景残留|跨设备、历史和恢复切换|cross-tool.mjs 检查实际 Mesh|A · 空设备无残留，活动设备与账本一致，S/cross/views.json|无实机空间标定|CLOSED|
|012|P2 验证，长文本|长 ID、故障和恢复理由|验收机 long-layout3.mjs，配置变形|A · 四尺寸交互通过，g20-3.log|未穷举字体与组合|CLOSED|
|013|P2 验证，性能回归|顺序参考与冷、热历史|HistoryIndex.cs、HistoryR1.mjs 计量缓存与跨度|A · 见 06、history-six/result.json|冷建成本|PARTIALLY CLOSED|
|014|P1 验证，候选需重跑|完整配置在线执行和独立 CLI|Inspect-Six.mjs、Compare-Six.mjs 查原槽、交付和摘要|A/B · 见 08、long/comparison.json|未长期并发压测|CLOSED|
