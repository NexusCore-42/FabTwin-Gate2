# 02 腔室恢复门禁

原 IsChamberLocation 只识别设备与腔室归属。按 work 逐片检查无法证明物理槽号有效，也无法发现另一片占用了相同地址。保留该函数作为归属判断，在 src/FabTwin.Equipment/FaultPolicy.cs 的 ChamberEvidence 统一验证完整占用。

1. 检查配置与运行态中的设备内腔室定义唯一、容量一致，按设备和腔室筛选 Material 的实际占用。
2. 槽号在 1 至 Capacity 之间且必须登记。不同晶圆不得共用同一槽，实际数量受容量约束。
3. 工单中的晶圆 ID 唯一、可解析，与实际在腔集合相等。拒绝其他机械手或其他腔室同时声明保管，也拒绝与加工冲突的在途预约。
4. EquipmentModule.cs 的故障清除、解除维护、切回 Remote 在真正解锁前走 RejectUnsafeUnlock。剩余互锁继续阻止恢复。EquipmentResources.cs 加工启动与结束复用物料校验。生产模式另核验活跃作业，原单机入口保留。
5. 拒绝发生在发布恢复事实、调度完成或迁移物料之前。测试检查无新增 Fact、无调度和原状态保留。实际 HTTP 过期请求还检查 revision、pendingCount、业务状态、指标均不变。

## CH 覆盖

|要求|ChamberRecoveryTests 输入或方法|预期|
|---|---|---|
|01–05|valid、slot-2、zero、negative、duplicate|仅合法单槽放行|
|06–10|capacity、other-chamber、wrong-owner、missing-id、duplicate-id|拒绝|
|11–12|extra、missing|拒绝不一致清单|
|13–15|DistinctAddressesAreIndependent|允许合法多槽、不同设备同名腔室和不同腔室同槽号|
|16–17|reservation、terminated|阻止带冲突或终止作业继续加工|
|18|ClearingEquipmentCannotResumeWhileChamberRemainsBlocked|最后一项互锁解除才能恢复|
|19–20|maintenance-off、equipment-remote|错误物料不能借切换控制绕过|

多槽证明针对合法资源地址和集合，未引入新的 Batch 调度策略。损坏物料是隔离读视图证据。S/chamber.log 共 27 项通过，包含附加 E10 与旧入口测试。
