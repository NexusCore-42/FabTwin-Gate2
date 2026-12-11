# FabTwin Studio · M0 仓库审计

## 基线

2026-12-10 检查了 `D:\code\fab`。起始分支为 `feat/gate3b-mes-rtd`，HEAD 是 `bdeb0671c1673b7292f0be9391a355523e865571`，工作区干净。该提交含 Gate 3B 实现、测试报告、验收清单、原始事实压缩归档及回放结果，可作为 Studio 分支的稳定基线。

| 阶段 | 仓库中的已验收实现 | 归档全量通过 |
| --- | --- | ---: |
| Gate 2 | 设备、物料、虚拟通信和单车物流。后续 Gate 2.6 归档另有 109 项回归 | 93 |
| Gate 3A | 多 OHT、轨道和控制区、MCS、容量与背压、保管权和死锁诊断 | 164 |
| Gate 3B | MES、FIFO RTD、生产闭环、六批重入场景和逐批不变量审计 | 231 |

验收依据请见 [Gate 2 测试及代码审查](../gate2-test-report.md)、[Gate 3A 记录](../gate3a-test-report.md)、[Gate 3B 记录](../gate3b-test-report.md)和[综合场景验收清单](../../artifacts/gate3b/scenario-verification.json)。

## 技术栈与边界

解决方案使用 C#、.NET SDK 10.0.401 和 `net10.0`。当前仓库无前端项目、Web API、WebSocket 或 SSE 服务。开发机具备 Node.js 24.22.3 和 npm 11.19.1。现有测试集中在 `FabTwin.Tests`，使用 xUnit 和真实 CLI 子进程覆盖内核、各域、组装、确定性和回放。本轮运行 `dotnet test FabTwin.sln`，231 项通过，0 失败，0 跳过，耗时 3 分 36 秒。M0 时点仓库尚无可运行的浏览器项目，浏览器截图与控制台检查从 M1 开始。

| 接口 | 实际用途 |
| --- | --- |
| `SimulationEngine`、`CommittedEventBus` | 进程内命令提交、步进、时间推进和提交后只读观察 |
| `JsonlJournal`、`SimulationReplay` | 逐事实批次记录、哈希链校验、只读恢复仿真状态 |
| `JsonSnapshotStore` | 版本化快照持久化。通用 CLI 有快照续跑入口，Gate 3B 的正式入口为运行与整份日志回放 |
| `gate3b-run`、`gate3b-replay` | 用真实案例生成或回放工程证据，`--report-dir` 输出生产、不变量和设备物流统计 |

实现入口见 [CLI](../../src/FabTwin.Cli/Program.cs)、[Gate 3B 运行器](../../src/FabTwin.Cli/Gate2ScenarioRunner.Production.cs)、[事件内核](../../src/FabTwin.Simulation/SimulationEngine.cs)和[持久化](../../src/FabTwin.Persistence/JsonlJournal.cs)。

本轮使用 `gate3b-run` 和 `gate3b-replay` 验证已提交的单批场景。两次输出一致，场景完成，3 片晶圆通过不变量检查。StateHash 为 `1870e59bf27e11c34479d47d8dbf13aee70015022637c18e0546aa27f0805386`。

## Studio 专用入口

M1–M2 使用从 Gate 3B 已验收资料生成的只读显示模型。配置提供设备和物流拓扑，日志及正式报告提供状态、选择关联、事件和实测指标。浏览器显示数据出处及截面时点。缺少测量坐标的布局以 Schematic 标识。新分支为 `feat/fab-twin-engineering-studio-ui`，前端独立位于 `frontend/`。启动实时运行、现场流接入及可控回放接口留待 M3，界面提供明确的能力状态。
