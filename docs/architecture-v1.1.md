# FabTwin 架构 V1.1

V1.1 细化 Gate 3A 的多车辆、共享交通和 MCS 订单边界，并拆分后续闸门。架构原则、原有领域职责和标准映射继续参照 [架构 V1.0](architecture-v1.md) 与 [架构决策](architecture-decisions.md)。这里记录设计与验收条件，阶段结果以实际测试报告为准。

## 启动基线和兼容性

- 实际解决方案为 `FabTwin.sln`，`global.json` 固定 SDK 10.0.401 并允许补丁滚动。Gate 3A.0 启动时 `main` 和 `origin/main` 指向 `fe6f880217cc79aaaee081fb56b681842c3dbebd`，工作区另有 Gate 2.6 的审查修复、测试和迁移草案。这些变更随基线核查。 [解决方案](../FabTwin.sln) · [SDK 配置](../global.json) · [Gate 2 测试报告](gate2-test-report.md)
- Gate 2 AMHS 配置有一个 `VehicleId` 和一条环线。`AmhsState` 保存单车节点与一条活动运输，`TimeBetween` 计算整段运输的预计耗时。Gate 3A 使用按车辆、执行、轨段、节点和许可索引的状态，运输由实际逐段事件推进。 [现有 AMHS 模型](../src/FabTwin.Amhs/AmhsModels.cs) · [迁移方案](gate3a-migration-plan.md)
- Gate 2 的 YAML、命令/API 和 `gate2-virtual-equipment-v1` 日志模型继续经原 `gate2-run`、`gate2-replay` 路径验收。Gate 3A 使用独立的领域状态键、命令及事实类型和清单模型版本。旧日志只能重建模型原来表达的状态，单车的整段计时无法提供确切的途中轨段。 [Gate 2 组合及回放](../src/FabTwin.Cli/Gate2ScenarioRunner.cs) · [运行清单](../src/FabTwin.Contracts/JournalRecords.cs)

## 项目边界

箭头从引用者指向被引用者。`Cim` 在 Gate 3A 只交付 MCS 子域。CLI 是唯一生产组合根，域模块间使用共享契约和只读状态协作。

```mermaid
flowchart LR
    CLI["FabTwin.Cli"] --> S["Simulation"]
    CLI --> P["Persistence"]
    CLI --> M["Material"]
    CLI --> E["Equipment"]
    CLI --> A["AMHS"]
    CLI --> C["CIM / MCS"]
    CLI --> H["EAP"]
    CLI --> K["Contracts"]
    S --> K
    P --> K
    M --> K
    E --> K
    A --> K
    C --> K
    H --> K
```

| 模块 | 权威状态与职责 |
| --- | --- |
| `FabTwin.Cim/Mcs` | 业务运输订单、优先级、期望源与目的地、取消或改派意图、执行关联和终态。对 AMHS 执行的观测带身份及版本 |
| `FabTwin.Amhs` | 车队健康与运动状态、车辆分配、拓扑与路径、交通许可和物理占用、运输执行及 E84 协调 |
| `FabTwin.Material` | Carrier、Wafer 唯一位置，实际保管方、物料槽位与物料预约。OHT 载货状态可从物料账本读取 |
| `FabTwin.Equipment` / `FabTwin.Eap` | 设备端 LoadPort、E84 端点及已有 E87/E90/E40/E94 行为，继续区分设备权威状态和 Host 投影 |
| `FabTwin.Simulation` / `FabTwin.Persistence` | 保留单写者内核、整数微秒时钟、`(SimTime, Delta, Phase, Sequence)` 全序、原子事实批次、非重入通知、日志、回放和快照基建 |

## 运输、交通和预约

1. **订单与执行。** 订单表达运输需求，AMHS 每次尝试有独立执行 ID 和版本，分配记录关联执行与具体 OHT。同一订单改派沿用业务 ID。MCS 完成订单需取得已提交的 AMHS 完成证据、Material 的预期目的地保管权、已结束的必要 E84 及已清算的预约。
2. **分车和仲裁。** 对有资格、空闲且路线可达的车，按到取货点的预计时间及稳定车辆 ID 比较。交通等待者按业务优先级、等待时间、请求顺序、车辆 ID 确定顺序。`IDispatchPlanner` 在同刻调度屏障报价，处理器复核当前状态并在同一批次提交变更。等待由事实或资源释放唤醒；状态未变时不可反复提交无效报价。
3. **许可与物理占用。** 进入前原子申请轨段、控制区和须预留的安全出口或等待位。进入后车辆位置明确为轨段，直到已到达合法出口才释放对应占有。预约与当前占用分开描述，同一归属已实占同一资源时按一份容量计算。故障或超时保留实占，过期事件必须核对执行及许可版本。
4. **货位与保管权。** 取货前核验或获得目的地货位预约。满仓以后续容量变化唤醒等待订单。改派验证现有令牌、预期 Carrier 版本和实际位置，在一个原子 Material 变更中交换目的资源。失败保留合法原预约及保管权。FOUP 搬运只改变载具位置，Wafer 的 CarrierSlot 归属保持。
5. **E84 和恢复。** 用已有设备端点与同一 Material 令牌关联车辆、执行和端口。取货前可安全取消，装车后需以实际保管权协调合法交付、改派或恢复。交接中及已交付时保留传感器确认的占用，迟到命令不可改写新会话。E84 属于仿真行为，尚未核验的 SEMI 定义沿用现有标记。 [标准映射](standards-mapping.md)
6. **死锁诊断。** 入口准入保留安全退出路径，目的地先预留，共享资源一次申请。诊断记录等待者、阻塞资源、持有方及可能的循环。只有核对剩余容量、有效未来释放、恢复条件和可推进工作后，才能判断死锁。

Gate 3A 的外部输入由场景提供运输订单、故障和恢复意图。内部完成由仿真事件与已提交事实产生。旁路观察者仅接收已提交批次。快照和事实回放通过现有内核与持久化接口保存和复原 Gate 3A 状态。完整运行中快照续跑扩展在 Gate 4B 验收。 [调度屏障](../src/FabTwin.Simulation/SimulationEngine.cs#L154) · [回放](../src/FabTwin.Simulation/SimulationReplay.cs) · [快照](../src/FabTwin.Persistence/JsonSnapshotStore.cs)

## 开发与验收路线

| 闸门 | 交付面及通过条件 |
| --- | --- |
| **Gate 3A.0** | 核对 Git、解决方案、现有 Gate 2/2.6 实现、回放边界及完整测试基线。记录 V1.1 和受影响 ADR |
| **Gate 3A.1** | 多 OHT 和独立执行分配。覆盖两车并发、同车和同 Carrier 互斥、健康筛选、单车兼容和 YAML 配置第三台车辆 |
| **Gate 3A.2** | 可验证的轨道拓扑、逐段运动、通行许可和共享控制区。验证同刻竞争、等待实占、释放唤醒和无效报价终止 |
| **Gate 3A.3** | 最小 MCS 订单生命周期及执行状态投影。覆盖重复命令、旧执行通知、取消和完整交付证据 |
| **Gate 3A.4** | 有限 Stocker/Buffer 与物料预约、目的地准入和背压。验证最后货位争用、释放恢复与过期令牌拒绝 |
| **Gate 3A.5** | 车辆、目标和 E84 异常，保管权保护，恢复与改派，等待图及运行状态分类 |
| **Gate 3A.6** | 场景与自动断言、逐提交不变量、重跑和只读回放、变形测试、运行摘要及性能基线 |
| **Gate 3B** | MES、FIFO RTD 与六批 Lot 的最小重入路线。根据已提交的运输、核验、加工和卸载结果推进工序访问 |
| **Gate 4A** | 生产 RTD、WIP/CQT、Setup 与批次协同，验证竞争策略、同刻异常和组批背压 |
| **Gate 4B** | RMS、Recipe Snapshot、完整领域回放及快照恢复 |
| **Gate 5A** | 独立验证 SECS-II、HSMS 和选定 GEM300 协议适配 |
| **Gate 5B** | FDC、SPC、R2R 与受约束的后续过程控制 |

Gate 3A 各子闸门按顺序交付，以 `dotnet test FabTwin.sln` 完整通过为进入下一阶段的条件。完成综合验收后等待项目方核准 Gate 3B。
