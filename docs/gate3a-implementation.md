# FabTwin Gate 3A 实施

本轮交付行为级多车运输、MCS 订单、实体货位与交通容量、异常处置和诊断。同一个 CLI 提供 Gate 2 单车场景以及 Gate 3A 车队场景的运行和回放。

## 运行

```powershell
dotnet test FabTwin.sln
dotnet run --project src/FabTwin.Cli -- gate3a-run configs/scenarios/gate3a_integrated.yaml integrated.jsonl --report-dir report
dotnet run --project src/FabTwin.Cli -- gate3a-replay integrated.jsonl --report-dir replay-report
```

Gate 3A 配置使用 `schemaVersion: 3`。节点、轨段、控制区、车队初始位置和存储／端口位置直接声明。每个 Stocker 或 Buffer 容量由其配置下的合法槽位数构成。场景命令请求具体槽位。零时点配置先装入 Material，再配置车队。每辆车有一个声明的载货位，OHT 内是否有载具从 Material 读取。

`--report-dir` 写出确定性摘要、逐批不变量、等待图和性能基线。退出码 0 表示运行正常结束，业务取消单独列计数。退出码 4 表示视界停止、阻塞、待外部输入、需要恢复或死锁等运行未完成。退出码 1 表示配置、日志或不变量失败。运行输出与回放输出共享领域摘要，实测耗时单独保存在性能文件中。

| 领域 | 实现入口与职责 |
| --- | --- |
| MCS | `McsModule` 接受业务订单、校验生命周期与干预，读已提交运输证据并投影业务状态 |
| AMHS | `FleetModule` 分车、选固定路线，维护车辆、执行、轨段与许可，并协调设备端点 |
| Material | `MaterialModule` 维护逐片 Wafer 和 Carrier 物理位置。旧预约令牌不可复用，可原子替换目的地预约 |
| Simulation | `SimulationEngine` 调度同刻屏障、写出原子批次，`SimulationReplay` 从事实重建 |
| Persistence | `JsonlJournal` 和 `JsonSnapshotStore` 提供原有日志、摘要和快照能力 |
| Equipment | `IE84EquipmentEndpoint` 由既有设备端口实现，检查方向、预约和真实占用 |
| CLI | 严格配置加载，组装模块和 Planner，输出运行与业务诊断 |

生产项目依赖图及分闸门范围见[架构 V1.1](architecture-v1.1.md)。可执行场景、测试范围和证据见[测试报告](gate3a-test-report.md)。

## 调度规则

车辆选择先按订单优先级，再按请求时点和稳定序号。分车检查健康、空闲、路线和 Material 预约可用性。候选车比较到取货点的固定路线时长，用车辆 ID 作最终破平。固定路线搜索按轨段 ID 邻接顺序选可达路径。

交通许可同时检查物理轨段、共享区及安全出口。车辆在实际进入轨段的提交中清除原节点占用。闭环环线满载等结构性等待保留实际在位资源并产生诊断。业务订单顺序、交通许可顺序和全部状态变化都来自已提交事实。

## 技术边界

本轮拓扑把每个节点视为具备明确容量的合法等待点，使用固定路径。Stocker／Buffer 按槽位建模，活动订单可经合法改派更换目的地。故障车的实物保管权由原车恢复或经合规改派处置。任意车辆之间的机械救援交接留待后续建模。
