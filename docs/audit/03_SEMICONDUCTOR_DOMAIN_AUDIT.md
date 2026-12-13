# 03　300 mm 制造语义

以物料守恒、资源互斥、身份可追溯、观测独立和可恢复为判据。这里的目标是工程仿真。设备差异为建议的建模维度，不把某家 Fab 规则当通用标准。外部范围依据见 [04](04_SEMI_PROTOCOL_AUDIT.md)、[09](09_INDUSTRY_BENCHMARK.md)。

|对象|代码与成立范围|缺口与后果|
|---|---|---|
|Fab、Bay|场景 YAML 的设备、节点、区与 frontend/src/visualization/layout.ts 的示意位置组合成厂|未见独立 Bay 及坐标、工区、路径净空约束，交通 zone 不能直接当 Bay|
|Equipment、Chamber|EquipmentModels.cs:7–62 分开健康、控制、维护、腔体加工、故障和准备，EquipmentTests 验证一腔暂停另一腔继续|可测资源互锁。EquipmentJobs.JobAllowsWork 与单 Active 限制作业并发，不能据此预测 cluster tool 吞吐|
|Load Port、Robot|LoadPortState、LoadPortObservation、RobotState、E84Endpoint、EquipmentResources 和 EquipmentJobs.HasVerifiedCarrier 构成泊位、访问、机械手链|Automatic/Manual、Ready/Busy/Blocked 是行为子集。未证明开门、映射器、真空过渡、双臂交换和运动学|
|FOUP、Carrier、Slot|Contracts/Gate2/MaterialContracts.cs:36–45 的 CarrierRecord、SlotMap、WaferReservation。FOUP 作为容器实例，25 槽可稀疏装片|教学合理。没有独立洁净等级、容器兼容性、空盒循环策略，槽位占用匹配不等于片号逐槽匹配|
|Wafer、History|WaferRecord 独立位置与版本，CarrierSlot 随容器间接定位。MaterialModule 管实物，EapModels.EapState.SubstrateHistory 存观测，Jobs.Processed 和日志存加工证据|可回查物理事实，但 Host 历史受上报约束。缺跨访问的统一逐片履历查询、工艺结果版本和遗失观测标记|
|Lot、Process Route|MesModels、MesModule、OperationVisit 按批、路线修订、工序索引、尝试区分访问。MesLifecycleTests 拒同载具重复活动认领|Lot 是生产集合，Carrier 是承载资源，Wafer 是实体，三者没有混同。当前绑定一个 carrier 和固定成员，拆合批、换盒、部分返工需时效关系|
|Recipe、PJ、CJ|EquipmentJobs 建立 PJ 的配方及片集、CJ 的 PJ 列表，验证回原槽。MesEquipment 为每次访问各建一个 PJ/CJ|设备能顺序执行多个 PJ，生产场景只走一对一。配方 ID、资格和时间未形成有审批和内容摘要的 RMS|
|Stocker、OHT、AMHS|FleetStorage、FleetHandoff、FleetTraffic、CarrierTransitions 管货位、租约、车辆和轨道|可测试满仓和抢占，未证明堆垛机周期、升降交接动画与物理间距。MesEquipment.BeginOutbound 分支每步回 Home，放大固定运输次数|
|MES、MCS、EAP|MesEquipment.NextEquipment 结算，McsModule 订单，EapModule 模拟事务|角色分开但共享真值，详见 [04](04_SEMI_PROTOCOL_AUDIT.md)。不可拿 Host 观察证明物理完成|

## 工艺判断

gate3b_reentrant_fab.yaml 的九台设备与两条路线可展示重复光刻、刻蚀和量测。重入用不同访问 ID，Gate3bScenarioTests 对 etch-first、etch-return 有异 ID 同设备断言。重入不等于按质量结果返工。

|类别|当前可解释行为|需要实测或新增的最小差异|
|---|---|---|
|Lithography|资格和固定时长|掩模资源、涂显与曝光衔接、换型|
|Etch|配方、Setup、故障和加工|按腔匹配及清腔周期约束派工|
|PVD、CVD|PVD 可按配方运行，未证明独立 CVD 行为|真空传输、腔序、沉积族切换与负载锁|
|CMP|通用加工，EquipmentBehaviors.ChamberUsage 可跟踪消耗|耗材阈值与维护影响需联动生产调度|
|Furnace|Gate 2 的 JoinBatch、BatchRun 和 gate2_batch_furnace.yaml|Gate 3B 逐片 PJ 路径不能当跨批炉管。需兼容矩阵、最小批、封批超时与全批失败语义|
|Metrology|SampleSlots、Measurement 与 gate2_metrology.yaml|主路线未证明抽样决策、结果触发 Hold 和补测|

## 物料与异常

MaterialLedgerTests 的重复 ID、同槽冲突、批移动拒绝、交换及回放，CarrierHandoffTests、Gate3bAudit.CheckDeviceOccupancy/CheckSettlement 提供正反证据。本轮未发现已证实的晶圆产生、消失、重复占位或保管权丢失。该结论只限已测范围。故障后片留腔符合保守处理，不能自动搬回。应逐提交检查固定身份集合、每片唯一位置、实体占用不超容量、预留与在途动作一一对应、每次访问每片加工次数以及出站前释放访问。额外反例应包括同样占槽集合但交换片号、搬运中目的地失效、未知启动结果后重试、加工后换盒。槽号集合可匹配而谱系错误，须独立维护预期清单。
