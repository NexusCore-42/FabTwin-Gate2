# 06 完工幂等

EapModels、EapModule 增加可选延迟再次投递。HostBoundaryTests.RetriedTerminalJobAfterSettlementCannotDuplicateAnyManufacturingEffect 使用不同消息身份，把同一终态放到结算后到达，检查真实 eap.report、Host 观测、作业和加工记录。与 LostFirstQueryUsesFreshIdAndLateReportCannotSettleTwice 一起覆盖查询补证和迟到报告。B 级，见 final.trx。允许通信事实增加，不允许重复执行、重复生产结算。未模拟真实网络。
