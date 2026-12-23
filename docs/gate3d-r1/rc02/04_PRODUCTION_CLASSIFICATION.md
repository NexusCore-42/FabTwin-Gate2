# 04 生产状态分类

- PS-10 · A。scripts/AdmissionRC02.mjs 让两个批次争用同一设备。140 µs 一批加工，另一批等待。资源释放后两批均完成，各自一次访问。没有将正常等待判成死锁。
- PS-11 · B/C。FleetReadinessTests.ClosedNodeCycleNeedsExhaustedCapacityAndNoEffectiveFutureRelease 使用实际物流订单和受限节点形成闭环。容量放宽或存在有效后续释放时不能仅按图环报警。ProductionStateClassifier 复用 FleetReadiness，覆盖没有生产批次时的物流闭环。分类测试挂接空 MES 投影，没有用真实六批制造死锁。
- PS-17 · A。scenarios/acceptance/gate3dr1_mixed.yaml 两台设备。65 µs #200 一批等待人工处置，另一批加工，显示 PartiallyRunning。保存并恢复到新会话后仍保持相同物料和生产状态。另一批完成后 #258 显示 AwaitingDisposition。授权查询原作业后案例关闭，#314 两批共三次加工、两次访问。

AdmissionRC02 对各边界比较顺序 proof、历史帧、实时状态、业务分类和 KPI。入口见 S/admission.log、S/results.trx、classification-rc02.json。工作台由 project.ts、LiveStudio.tsx、language.tsx 展示分类计数，独立生产能力与处置责任可以共存。
