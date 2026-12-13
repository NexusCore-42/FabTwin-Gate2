# 05　仿真与调度可信度

## 执行与因果性

SimulationEngine.cs 的 Submit 对 CommandId 和指纹去重并拒绝过去时间。KernelState.cs:9 用 PriorityQueue，EventKey 按时刻、轮次、阶段、序号处理。FindNext 在同刻工作清空后询问 planner，首个提案入账，再执行。Execute 先 Plan 再封存 draft，拒绝与执行都有证据，EnterWriter 防止重入。当前模型串行消除同写者竞争，外部并发到达顺序仍需记录。相同 seed 不覆盖输入顺序、版本、外部时钟差异。

SimulationEngineTests 覆盖 ClockExecutesByTimestampRoundPhaseAndSequence、FailureBeforeDurabilityDoesNotExposeMutation、ZeroDelayLoopStopsAtTheLastCommittedBoundaryWithCausation、EventBudgetAlsoGuardsLargeSingleRounds、RandomStreamsAreIndependentAndRecoverable。MaxDelta/MaxEventsPerTime 保护同刻爆炸，不能保证跨时刻活性。固定 planner 顺序可能让后序策略长期等待，尚无饥饿证明。建议记录上次真实进展、连续重试数和最大队龄，区分有计划释放、等外部决策和闭环阻塞。

## 策略与失效边界

|机制|证据|判断|
|---|---|---|
|派工|Rtd/FifoDispatch.Evaluate 的 ReadySince、ReleaseTime、LotId、VisitId、EquipmentId、LoadPortId；FifoDispatchTests|稳定跳过不合格候选，提交重验。Lot priority 不能据此理解为加急策略。未优化 CQT、批等待、换型|
|WIP 与资源|MesDispatch、MesTransport、MesEquipment，Gate3bAudit.CheckClaim/CheckDelivery|访问贯穿去程、加工、返库才结算。可追溯但保守，每站回库影响运输负载和瓶颈归因|
|选车与路由|FleetAssignmentTests，FleetTopology.Route/FindPredecessors|先按段 ID 建有向邻接并 BFS，最少跳数。即使比较行程时长，也受预先选择的路线限制。[08](08_TEST_AND_VALIDATION.md) 的 10 对 2 反例|
|多车与防撞|FleetTrafficTests 验证同刻故障、容量超过一和等待释放，FleetStorageTests 验证末席竞争|节点、段和区容量是离散互斥。没有车长、速度曲线、追尾距离证明。3D 同点错位显示仅为可读性|
|保管与背压|McsOrderTests、CarrierHandoffTests、FleetStorageTests，Gate3bE84InterlockTests|订单完成依赖交付和交接释放，目标不可用应维持载货占位。通过已测路径，未覆盖所有多故障交错|
|死锁|Amhs/FleetReadinessTests 检查封闭循环、无关释放和快照，相关场景为 configs/scenarios/gate3a_deadlock.yaml|能诊断选定循环，不能推论任意路网无死锁、无活锁或能自主解环|
|恢复|FleetRecovery、Gate3aRecoveryScenarioTests、Gate3bScenarioTests 和本轮丢响应实验|故障停机及旧事件抑制有价值。设备、订单与 Host 的联合对账仍需专门状态|

## 扩展成本

理论上常规堆入出队 O(log Q)，KernelState.Snapshot 另需对 pending 排序。FleetTopology 每次搜索含排序，约 O(E log E + V)，拓扑验证还按起点重复。固定图可缓存候选路径，动态禁行需版本化失效。FIFO 每批通过 Visits.Single 找当前访问，L 批、H 历史访问最坏 O(LH)，另有排序与工具资格扫描。Gate3bDispatchResources.ReadJob 反序列化设备账本，ReadReceipt 线性搜索，EapState 的 Transactions、ReportsSeen、SubstrateHistory 随历史增长。Gate3bAudit 还保留 runs、processed 和指标。不能用事件堆复杂度估算整机性能。

[08](08_TEST_AND_VALIDATION.md) 给出墙钟和文件规模。优先采样 JSON 序列化、状态复制、审计与刷盘各自耗时，测分配量、峰值 RSS、每千提交字节、事件吞吐，分离在线与回放。再对只读版本建索引和增量投影，以 replay 哈希不变为约束。未做 CPU 火焰图、无限时域、随机长期公平性或独立百车压测。
