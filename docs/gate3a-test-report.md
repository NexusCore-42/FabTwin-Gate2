# FabTwin Gate 3A 测试报告

## Gate 3A.0 基线

- 分支 `main` 跟踪 `origin/main`。起始提交为 `fe6f880217cc79aaaee081fb56b681842c3dbebd`。启动时工作区已有 Gate 2.6 的取消处置、Runner 结果分类和 EAP 投影版本修复及其测试，保留全部变更。
- Windows，.NET SDK 10.0.401，`dotnet test FabTwin.sln` 实际结果为 **109 通过，0 失败，0 跳过**。原 Gate 2 归档基线为 93 项，其余为 Gate 2.6 回归。
- 按现有启动路径核对单写者内核、事件排序、提交屏障、Material 权威和独立持久化。详见 [架构 V1.1](architecture-v1.1.md) 和 [Gate 2.6 验收](gate2.6-test-report.md)。

## Gate 3A.1 车队

`dotnet test FabTwin.sln` 实测 **123 通过，0 失败，0 跳过**。新增断言覆盖按行驶时长和车辆 ID 分配、双车与多单、故障车辆排除、重复请求、预约、第三台车的 YAML 配置及回放。保留 Gate 2 的单车入口和原有回归。

## Gate 3A.2 轨段和共享控制区

`dotnet test FabTwin.sln` 实测 **132 通过，0 失败，0 跳过**。同轨段和不同轨段共享控制区的竞争均覆盖容量 1 和容量 2。测试核对等待车辆实际所在节点、同刻释放与下一次许可、同刻故障屏障、资源持有和事实回放。三个 CLI 场景覆盖组合接入、实物取放和已交付状态。

## Gate 3A.3 MCS

`dotnet test FabTwin.sln` 实测 **138 通过，0 失败，0 跳过**。修复新增测试夹具的构造器重载后绿灯。用例核对同一业务订单与执行关联、拒绝重复订单和过期观察、实际交付且预约释放后才投影完成，以及对旧入口的隔离。

## Gate 3A.4 容量与背压

`dotnet test FabTwin.sln` 实测 **144 通过，0 失败，0 跳过**。Stocker 和 Buffer 的满仓等待、实物取货释放容量、同刻唤醒、最后一席竞争和已装货时目的地失效均有独立断言。成功改派与冲突改派分别验证，有效令牌替换后旧令牌不能释放其预约。首次集成测试将两种真实等待原因误判成重复，已修正测试以分别核对原因出现和清除。

## Gate 3A.5 故障、取消与恢复

`dotnet test FabTwin.sln` 实测 **152 通过，0 失败，0 跳过**。四个 CLI 场景和三个新领域测试覆盖实际装载故障、轨段占用、原车按余量续跑、单订单重新派车并拒绝过期取消、原子换目标、已物理交付后的 E84 重新确认，以及载货取消后安全卸到替代货位。

## Gate 3A.6 综合验收

最终 `dotnet test FabTwin.sln` 为 **164 通过，0 失败，0 跳过**。新增测试覆盖逐批约束、快照后只应用日志尾部、封闭等待环与仍有可释放资源的情形、Stocker 货位互等、场景确定性及变形。旧版 109 项基线随全量套件一起通过。

| 场景 | 期望运行结果 | 审计目标 |
| --- | --- | --- |
| `gate3a_normal_transport.yaml` | `completed / 0` | 双车分配、独立取放和端口交付确认 |
| `gate3a_zone_contention.yaml` | `completed / 0` | 不同轨段争用共享区，获准次序稳定 |
| `gate3a_segment_contention.yaml` | `completed / 0` | 同一轨段容量和等待节点占用 |
| `gate3a_stocker_full.yaml` | `completed / 0` | 满仓等待，实际取货释放后续行 |
| `gate3a_buffer_full.yaml` | `completed / 0` | Buffer 容量、背压与待发订单 |
| `gate3a_loaded_oht_fault.yaml` | `completed / 0` | 载货故障、故障段和原车恢复 |
| `gate3a_destination_invalid.yaml` | `completed / 0` | 运输中目标失效并原子改派 |
| `gate3a_cancel_timeout.yaml` | `completed / 0` | 安全取消一单，独立运输超时并恢复 |
| `gate3a_e84_recovery.yaml` | `completed / 0` | 已实际交付，显式恢复 E84，避免重复交付 |
| `gate3a_deadlock.yaml` | `deadlocked / 4` | 两车互等，满节点且无有效未来释放 |
| `gate3a_integrated.yaml` | `completed / 0` | 并发、争用、满仓、载货故障、合法改派和安全取消 |

使用已构建 CLI 对每个场景运行两次，核对两份 JSONL 的完整文件 SHA-256，以及运行、重跑和日志回放的完整摘要。证据含每场景状态、事实批次数、StateHash、CheckpointHash 和日志链摘要。运行和回放的事实顺序来自原日志。源文件与摘要见 [11 个场景验证清单](../artifacts/gate3a/scenario-verification.json)。

11 个场景均通过复跑及回放，其中 10 个正常结束。死锁场景按预期返回退出码 4。使用当前 CLI 读取 Gate 2 归档版成功场景日志，StateHash 与 CheckpointHash 均和旧版一致。

## 逐批不变量和性能

回放观察器在每批事实应用后检查 Carrier、Wafer 和车辆身份及合法唯一位置，槽位和轨段、控制区、出口容量，E84 实际占用和会话令牌，订单、执行、预约之间的关联，以及同一运输尝试的取货和交付次数。活动在途车队写入已存在的快照存储器，加载快照并应用日志尾部后，检查点摘要与在线一致。

综合场景对 54 批事实、75 条事实执行检查，零违例。完成 1 单、安全取消 1 单，2 单出现恢复事件后到达终态。虚拟统计窗口 130 µs，调度队列峰值 12。死锁场景检查 20 批、28 条事实，保留实际占用，没有虚假释放。见 [综合不变量](../artifacts/gate3a/integrated/invariants-report.json) 和 [死锁等待关系](../artifacts/gate3a/deadlock/wait-for.json)。

订单等待按未分配订单的时间积分。交通阻塞按阻塞车辆计时，Stocker／Buffer 等待按受占用或预约影响的订单计时。OHT 利用率为有载及空载运动时间除以统计窗。故障占轨仍计入轨段占用，轨段利用率为占用车时除以容量与统计窗的乘积。墙钟时间与日志字节在性能文件中记录，墙钟时间不进入领域决策或摘要。见 [综合性能基线](../artifacts/gate3a/integrated/performance-baseline.json) 和 [死锁场景性能](../artifacts/gate3a/deadlock/performance-baseline.json)。
