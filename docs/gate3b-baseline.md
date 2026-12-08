# FabTwin Gate 3B.0 基线

## 起始工作区

起点是 `main`，跟踪 `origin/main`。提交 `fcd0093bc7ede0dd510cb0fed973ec941eee58c1` 与任务参考提交一致。首次检查工作树干净。仓库历史还包含 Gate 2 提交 `fe6f880217cc79aaaee081fb56b681842c3dbebd`。本地开发分支 `feat/gate3b-mes-rtd` 从同一 Gate 3A 提交建立。

`FabTwin.sln` 含 Contracts、Simulation、Persistence、Material、Equipment、Amhs、Cim、Eap、Cli 及测试项目。`global.json` 固定 .NET SDK 10.0.401、`latestPatch` 策略。实际环境为 Windows、该 SDK 和 .NET 主机 10.0.15。

## 当前执行结果

| 命令 | 实际结果 |
| --- | --- |
| `git status`、`git log -5 --oneline`、`git branch -avv` | 起始分支和远端同提交，无起始未提交文件 |
| `dotnet --info` | SDK 10.0.401，主机 10.0.15 |
| `dotnet restore FabTwin.sln` | 成功 |
| `dotnet build FabTwin.sln` | 成功，0 警告，0 错误 |
| `dotnet test FabTwin.sln` | 164 通过，0 失败，0 跳过，测试耗时约 19 秒 |

Gate 3A 归档记录 164 项测试和 11 个场景。上表来自本次实际命令。归档场景运行与报告仅作为既有证据使用。[SDK 配置](../global.json) · [Gate 3A 归档测试](gate3a-test-report.md) · [归档场景清单](../artifacts/gate3a/scenario-verification.json)

## 现有实现边界

- `Gate2ScenarioRunner` 的组合根组装 Material、Equipment、EAP、AMHS 或 Fleet，以及 Gate 3A 的 MCS；命令通过各域的 handler 表注册，归约器按事实所属域更新有名状态项。运行／回放会检查模型版本、内核版本、时间单位、初始状态和随机算法；Gate 2 模式与 Gate 3A Fleet 模式保持各自标识。[组合根与运行](../src/FabTwin.Cli/Gate2ScenarioRunner.cs) · [Fleet 模式](../src/FabTwin.Cli/Gate2ScenarioRunner.Fleet.cs)
- `SimulationEngine` 使用整型微秒时钟及 `Time + Delta + Phase + Sequence`。同时间片已入队命令执行完毕后才询问 Planner，提案经 Handler 复核，再原子应用事实批次。通知观察者读取已提交批次。[事件时间](../src/FabTwin.Contracts/SimulationTime.cs#L50) · [调度屏障](../src/FabTwin.Simulation/SimulationEngine.cs#L154) · [事务发布](../src/FabTwin.Simulation/SimulationEngine.cs#L262)
- Material 是保管权和 Wafer 位置写入方。MCS 通过 Gate 3A 的版本化运输证据跟踪业务订单。EAP 调用既有 Equipment 行为服务并记录 Host 响应，Equipment 自己维护作业状态。Gate 3B 在 CIM 增加生产阶段，继续通过只读状态与已提交事实协作。[Material](../src/FabTwin.Material/CarrierTransitions.cs) · [MCS 契约](../src/FabTwin.Contracts/Logistics/TransportDemand.cs) · [EAP](../src/FabTwin.Eap/EapModule.cs) · [Equipment 作业](../src/FabTwin.Equipment/EquipmentJobs.cs)
- JSONL、规范化哈希和事实回放支持 Gate 2 和 Gate 3A 的已有场景。现有测试验证在途中间态写入快照并对日志尾部回放；Gate 4B 负责扩展全领域持续运行的 CLI 恢复能力。[快照](../src/FabTwin.Persistence/JsonSnapshotStore.cs) · [回放](../src/FabTwin.Simulation/SimulationReplay.cs) · [Gate 3A 架构审查](gate3a-architecture-review.md)

## Gate 3A 风险回归

`FleetReadiness.Analyze` 从交通和仓储等待关系查找闭环。参考提交使用全局未来事件和恢复状态抑制闭环判断。先新增回归，实际复现 **4 失败、5 通过**。包括无关 Equipment 命令、旧版本恢复、以及独立车辆行驶或故障掩盖真实循环。相关的有效到达事件释放阻塞轨段用例原先就能通过。

最小修复按等待资源类型、资源标识和当前持有车辆匹配未来证据。到达需匹配有效许可、车辆、尝试及计时版本。到达节点时，出口预约转为实际节点占用；释放判断不把该转换计作腾空。物料取货和恢复需匹配当前实物位置和预约。去掉无关故障对整个等待图的抑制条件，保留独立恢复状态的 CLI 优先级。定向复验 **9 通过、0 失败**。[等待图](../src/FabTwin.Amhs/Fleet/FleetReadiness.cs#L14) · [未来释放](../src/FabTwin.Amhs/Fleet/FleetTraffic.cs#L105) · [复现测试](../tests/FabTwin.Tests/Amhs/FleetReadinessTests.cs)

修复后 `dotnet test FabTwin.sln` 全量实测 **169 通过、0 失败、0 跳过**。本次另重跑并回放 Gate 3A 的 11 个现有场景。十个获得预期正常结果，死锁场景得到预期异常结果。每个场景的运行与回放摘要一致，逐批不变量检查通过。

`FleetTopology.Route` 对按轨段 ID 排序的邻接关系执行确定性 BFS。当前选择最少轨段的固定可达路径，同跳数稳定破平。轨段时长用于执行计时和车辆分配估时。BFS 的路径度量允许在不等时长图上选到比其他路径更慢的路线。已验证拓扑覆盖各节点到物流端点的可达性；本轮保留该固定选择，不引入带权路径或动态拥堵优化。[路径规划](../src/FabTwin.Amhs/Fleet/FleetTopology.cs#L60)
