# 00–03 产品、基线、架构与实施路线

目标用户是一位在 Windows 本机操作虚拟厂的 CIM 工程师。验收以能否独立投产、追踪物料、制造故障、检查证据和安全恢复为准。范围截至 Gate 3C。协议均为行为仿真，外部 EAP 联调和 Gate 3D 设备内部可视化留到后续阶段。

## 01 基线

分支 feat/fab-twin-engineering-studio-ui，HEAD b311f0576e0909606ce52555b9d6fe18ce0f7422。起点包含未提交的工程工作台和 R.1 修改，直接与 HEAD 比较会混入这些变化。审查来源为 docs/audit、docs/gate3b-r、docs/gate3b-r1。重点是撤权丢包时的保管证据、部分加工中止与故障规则恢复。整改与剩余边界见 [04](04_RECOVERY_CLOSURE.md)。

实测起点为后端 274 项、前端 17 项通过。原始记录在 artifacts/gate3c/baseline 的 baseline.trx 和 node.log。保留原有 CLI、归档入口、测试与历史数据。

## 02 架构

```mermaid
flowchart LR
  Studio[React /live] -->|REST Intent| Server[FabTwin.Server]
  Server -->|会话互斥| CLI[CLI ProductionSessions]
  CLI --> Engine[SimulationEngine]
  Engine -->|命令| Modules[MES / MCS / AMHS / Equipment / EAP / Material]
  Modules -->|原子事实| Engine
  Engine --> Log[Persistence JSONL / Snapshot]
  Log -->|提交前缀| History[历史只读视图]
  History --> Studio
  Server -->|SSE 版本 + REST 投影| Studio
```

Server 引用 CLI 组合根，共享生产装配。内核继续按微秒、Delta、Phase、Sequence 全序处理，沿用派工屏障、提交总线与原子批次。Material 管辖物料与保管权。工程师可同时审计设备实际状态和 Host 观察，MES 的决策权限不因此扩大。禁止从前端回写投影。

## 03 实施与交接

先收敛遗留故障，再建立运行边界、服务与实时投影。随后接入生产、设备、物流和故障命令，最后验收工作台、场景与一致性。阶段文件、复验入口及遗留问题见 [进度](PROGRESS.md)。文档按职责合并相邻编号。
