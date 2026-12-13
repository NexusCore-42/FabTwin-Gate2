# 11　重新验收

以 docs/architecture-decisions.md:103、architecture-v1.1.md:65–68、gate3b-implementation-plan.md 和各 Gate 的场景为范围。PASS 指指定行为基线有本轮可执行正反证据。PARTIAL PASS 指有运行切片但关键工程验收未闭合。FAIL 需要具体失败，NOT IMPLEMENTED 指目标交付未形成，NOT VERIFIED 表示证据不够。未把未来门槛倒算为过去实现失败。

|Gate|结论|成立的范围及直接证据|不能签发的能力|
|---|---|---|---|
|2|PASS|行为型虚拟设备与物料。MaterialLedgerTests、EquipmentTests、HostCommunicationTests、Gate2OutcomeTests、Gate2ScenariosTests 本轮通过，含失败、双片、故障、授权拒绝、维护和撤销|不授予真实 GEM、真空运动或产能模型通过|
|3A|PASS|离散多车物流基线。FleetTrafficTests、FleetStorageTests、FleetReadinessTests、McsOrderTests、Gate3aRecoveryScenarioTests 均通过，含闭环、载货故障和过期证据|不保证加权最短时、任意路网无死锁、物理碰撞安全|
|3B|PARTIAL PASS|固定路线 MES、FIFO 与返库结算有实证。新跑完整 150 片及内置回放通过，39,854 提交与历史日志文件哈希吻合，见 [08](08_TEST_AND_VALIDATION.md)。Gate3bAuditTests 能拒绝缺失真实执行的结算|场景通过。本轮没有另起第二次完整新跑及独立 CLI 回放来重走专项验收脚本。Host 真值旁路和不确定执行恢复另作 3B-R 准入条件|
|4|NOT IMPLEMENTED|4A 所需的可比生产策略、WIP/CQT、Setup/Batch 联合调度未形成。4B 有快照原语和只读回放，但无生产域 CLI 全流程恢复、RMS 与配方快照交付|FIFO、Gate 2 炉批和 Gate 1 resume 只能作前置资产|
|5|NOT IMPLEMENTED|5A 无经独立验证的 E5/E37 与 GEM300 适配，5B 无 FDC、SPC、R2R 闭环。EapModule 和 Measurement 是先行组件|协议符合性单列 NOT VERIFIED，未取得标准正文或对端向量|

**单独的 Studio 回归为 FAIL**。frontend/scripts/browser-smoke.mjs:145–157 仍要求禁用播放，独立归档播放探针通过。该失败不改变后端 Gate 2/3A。与历史 3B 验收的主要区别在于本轮独立签发尺度，不声称旧结果造假。

## 新门槛

1. **3B-R1 证据与恢复**。保留旧基准，补漏回执、错槽、观测晚到、载货故障的跨域场景。只允许审计器全知。未知执行不能再次加工，恢复后一次结算或保持带理由的 Hold。
2. **3B-R2 运行一致性**。前移 4B 的最小续跑切片。在装载、加工、运输任一点切开，与连续执行比对业务事实、未决命令、随机流和占用。做完完整双跑、独立回放和可定位的浏览器验证。
3. **4A**。FIFO 冻结成基线，先引入一条可解释的 CQT 策略及加权路径，随后比较换型和兼容批。约束零违反优先于吞吐。**4B** 再扩展配方审批与恢复版本迁移。
4. **5A**。允许现在准备资料和向量，正式门槛为选版、独立对端、正负报文和时间边界。**5B** 等待有质量模型、数据血缘与可回滚控制后再启动。
