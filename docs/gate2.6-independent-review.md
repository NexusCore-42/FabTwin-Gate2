# FabTwin Gate 2.6 独立审查

审查基准为 `main` 上的 Gate 2 提交 `fe6f880217cc79aaaee081fb56b681842c3dbebd`。Gate 2.6 修复保存在该提交之上的工作树。下文的源码行号对应审查时工作树。基线、复现和最终全量回归结果见 [Gate 2.6 测试报告](gate2.6-test-report.md)。

## P1-01 · AMHS 单车假设

**成立，Gate 3A 扩展，风险高。** `AmhsDefinition` 只有一个 `VehicleId`，`AmhsState` 只有一个 `VehicleNode` 和一个由该 ID 构造的 `Oht` 载位，`Active` 从全部未结束运输中取唯一执行。`Request` 一遇到 `Active` 就拒绝新请求。最小复现是在正常入库任务完成前提交第二个独立源位和目标位的订单。即使两个订单的物料与货位不冲突，第二个请求也会被全局活动执行挡住。[AmhsModels.cs](../src/FabTwin.Amhs/AmhsModels.cs#L7) · [AmhsModule.cs](../src/FabTwin.Amhs/AmhsModule.cs#L121)

Gate 2.6 保留单车语义和已有竞争测试。多车迁移将车辆、活动执行和分配各自按 ID 索引，载位由车辆配置导出。新测试需要覆盖两个独立执行、单车禁止双分配、两车禁止重复分配同一 Carrier，以及故障车辆参与候选过滤。[CarrierHandoffTests.cs](../tests/FabTwin.Tests/Amhs/CarrierHandoffTests.cs#L42) · [Gate 3A 迁移方案](gate3a-migration-plan.md#1-状态和职责)

## P1-02 · 轨段级运输

**成立，Gate 3A 扩展，风险高。** `TimeBetween` 用单向环线相差步数乘固定 `SegmentDuration`。从源到目标的行程只安排一次总时长计时，到达时才更新车辆节点。最小复现是在相隔两个或更多环线段的节点间搬运，在行程中间检查车辆状态。状态仍给出上一节点，而且没有轨段进入、退出、占用或共享区许可事实。[AmhsModule.cs 的阶段推进](../src/FabTwin.Amhs/AmhsModule.cs#L145) · [TimeBetween](../src/FabTwin.Amhs/AmhsModule.cs#L312)

Gate 2.6 保留原估时和现有计时。Gate 3A 复用虚拟时间、事件阶段、带版本计时、运输阶段、E84 端点及 Material 接口，新增轨段/控制区/安全出口联合许可与实际占用。分配与通行必须从已提交状态推进。新增验收要区分同轨段竞争、不同轨段的同区竞争、资源占满及有效释放后继续。[Gate 3A 迁移方案](gate3a-migration-plan.md#2-从总时长迁移到轨段事件)

## P1-03 · Material 预约模型

**边界缺口成立，Gate 3A 扩展，风险高。** Material 已是 Carrier 位置的唯一写入方，预约支持不同车辆载位间的冲突验证，拒绝重用旧令牌，移动要匹配当前位置与预约，释放要匹配实物位置。当前 AMHS 以固定行程调用接口，预约没有原子替换动作、显式的预期 Carrier 版本或备用目的地动作。最小边界复现是 Carrier 已在车上且目标失效时，用原令牌尝试放到合法的其他空槽，现有移动规则会拒绝超出预约的行程。当前模型没有模拟 OHT 自身载货故障和救援的命令。[MaterialModule.cs](../src/FabTwin.Material/MaterialModule.cs#L10) · [CarrierTransitions.cs](../src/FabTwin.Material/CarrierTransitions.cs#L44) · [AmhsModels.cs 的命令](../src/FabTwin.Amhs/AmhsModels.cs#L43)

Gate 2.6 保留 Material 的模型和接口。取消修复复用同一令牌的释放方法，原有旧令牌回归继续断言旧释放不能解除新预约。Gate 3A 在 Material 内加原子改派，联合校验令牌、执行版本、Carrier 版本、真实位置以及新目标准入。车辆故障期间，Carrier 与占据的载位按真实位置保留。[CarrierHandoffTests.cs](../tests/FabTwin.Tests/Amhs/CarrierHandoffTests.cs#L73) · [Gate 3A 迁移方案](gate3a-migration-plan.md#3-预约和取消迁移)

## P1-04 · 运输取消

**成立，已修复可安全结束的取货前取消，风险高。** Gate 2 的 `Abort` 进入 `RecoveryRequired` 并保留预约。再次中止被拒绝，源位确认后原有恢复只会重新尝试。最小复现是从 Stocker 发起运输，在提取计时前中止或超时，确认 Material 仍在源位。旧版此时无法直接结束该运输。[Abort 和计时推进](../src/FabTwin.Amhs/AmhsModule.cs#L73) · [Fail / Recover / Finish](../src/FabTwin.Amhs/AmhsModule.cs#L199)

| 物理阶段 | Gate 2.6 处置 |
| --- | --- |
| 取货前，Carrier 在原源位 | 恢复命令可明确指定 `CancelAtSource`。核对实际位置，释放匹配的 E84 锁与 Material 预约，在同一事实批次进入 `Cancelled`，保留源位 |
| 取货后，Carrier 已在 OHT | 拒绝按源位取消，保持预约和车上保管权，可用原有恢复继续运输 |
| E84 交接中 | 依据最后确认的物理位置处置。若仍在出库源端且会话匹配，可安全取消。若仍在车上，保留恢复要求 |
| 已物理到达目的地 | 恢复对账后完成原交接，维持实际目标占用。确认源位取消被拒绝 |

新增用例覆盖中止和超时后取消、出库源端口仍占用、旧计时失效、新运输可执行，以及装载或交付后拒绝取消并保留原恢复路径。采用可选字段，旧恢复请求沿用此前行为。备用目标和救援留待 Gate 3A，只有合法物理操作才能改变车上保管权。[RecoverTransport 契约](../src/FabTwin.Amhs/AmhsModels.cs#L13) · [取消分支](../src/FabTwin.Amhs/AmhsModule.cs#L215) · [新增用例](../tests/FabTwin.Tests/Amhs/CarrierHandoffTests.cs#L90)

## P1-05 · Runner 结果判定

**成立，已修复，风险中高。** Gate 2 将拒绝的外部命令和整个 Host 事务历史中的拒绝、超时视为全场失败。复现之一是使验证回应丢失，随后通过查询成功读回已验证 Carrier。另一个复现是 E84 恢复后再次请求同一恢复，已完成的场景会因重复命令被拒绝而报失败。E84 恢复后没有后续拒绝的样例在旧版可正常完成。[原逻辑](https://github.com/NexusCore-42/FabTwin-Gate2/blob/fe6f880217cc79aaaee081fb56b681842c3dbebd/src/FabTwin.Cli/Gate2ScenarioRunner.cs#L101)

修复将业务拒绝、Host 超时或否定答复、历史恢复及取消计数留在摘要。运行分类依据初始化、已接受作业的终态、当前恢复标记、未来事件和未完成状态。已接受 CJ 后被中止、严格炉批过期等真实作业失败仍报 `failed`。运行和日志回放使用相同分类规则，新增 CLI 用例比较两者输出和退出码。当前 Runner 只能判断已接受工作的现状，场景必达目标仍需验收断言。[修复后的 Report](../src/FabTwin.Cli/Gate2ScenarioRunner.cs#L104) · [新增 CLI 用例](../tests/FabTwin.Tests/Integration/Gate2OutcomeTests.cs#L10)

Gate 3A 应将运行状态和订单状态分别维护。运行可区分已完成、到达视界、等待外部输入、资源阻塞、需恢复、已证实死锁和致命错误。单次订单拒绝、取消或已经恢复的历史故障可作为诊断与业务终态。无待执行事件时仍需检查能否合法恢复、是否存在外部输入以及约束资源，才可判定死锁。

## P1-06 · 固定时间场景

**成立，外层时序测试属于 Gate 2 范围，迁移风险中。** Gate 2 场景固定在 1 µs 下达运输、21 µs 发身份验证、36 µs 启动 CJ、63 µs 请求回仓。Runner 一次提交配置中的命令。AMHS 与设备内部已经按事实和计时驱动。将环线轨段耗时从 10 改为 18 µs，保持其他输入不变，归档版返回 `failed/4`。JSONL 第 25 行记录了设备未准备好识别 Carrier；修改只涉及约定的时点顺序。[gate2_happy_path.yaml](../configs/scenarios/gate2_happy_path.yaml#L39) · [Gate2ScenarioRunner.cs](../src/FabTwin.Cli/Gate2ScenarioRunner.cs#L21)

本轮保留 Gate 2 时序夹具。设计的最小工序闭环由已提交的入库完成及真实目标保管权触发 E87 验证，串接身份、槽图与访问结果，再依据实际加工终态、回槽和卸载前提请求回仓。Gate 3A 用已提交运输事实推进物流，工序闭环按后续闸门范围接入。新增验收应拉长交通和通信时延，检查业务还能根据新时序推进。[Gate 3A 迁移方案](gate3a-migration-plan.md#4-最小工序闭环)

## P1-07 · EAP Carrier 投影版本

**成立，已修复，风险高。** 原 Carrier 投影用 `ObservedAt >= prior.ObservedAt` 更新每个设备端口。同一虚拟时间的版本 17 先到、版本 16 后到时，后到的较旧观察曾覆盖验证字段。端口空置后，同一时刻的旧观察也能把 Carrier 写回投影。严格更早时点的迟到报告和同一消息 ID 去重已有控制。[EapModule.cs](../src/FabTwin.Eap/EapModule.cs#L141)

设备通过可选 `SourceStateVersion` 发布读取时的状态版本，或将要提交的事实批次版本。EAP 按设备和端口接收严格较新的已版本化状态，同版本和落后的版本不更新，旧消息 ID 仍按原规则去重。旧日志中双方均无版本时保留原时间比较以兼容回放。新增测试覆盖同刻乱序、严格较早的迟到观察、重复消息及重复版本、离开后旧报告、旧日志顺序，并验证实际设备响应版本来自事实批次。[EquipmentCommunication.cs](../src/FabTwin.Equipment/EquipmentCommunication.cs#L130) · [投影用例](../tests/FabTwin.Tests/Eap/CarrierProjectionOrderingTests.cs#L16) · [Host 实际响应版本用例](../tests/FabTwin.Tests/Eap/HostCommunicationTests.cs#L50)

## 保留的基础设施

复用 Material 与 Persistence 项目，CLI 为组装入口。整数微秒 `SimTime`，事件键 `Time + Delta + Phase + Sequence`，单写者事务，提交事实后的 `CommittedEventBus` 以及 `IDispatchPlanner` 的同刻屏障均用于后续迁移。回放沿用现有 JSONL 和 Checkpoint。Gate 2 CLI 提供领域日志回放，完整领域的快照续跑仍需后续闸门验证。[事件键](../src/FabTwin.Contracts/SimulationTime.cs#L50) · [仿真引擎](../src/FabTwin.Simulation/SimulationEngine.cs#L154) · [快照存储](../src/FabTwin.Persistence/JsonSnapshotStore.cs) · [回放](../src/FabTwin.Simulation/SimulationReplay.cs#L7)
