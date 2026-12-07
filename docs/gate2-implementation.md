# FabTwin Gate 2 实施记录

Gate 2 使用已确认的架构和本次单独提供的 Gate 2 任务。V1.0 规划表将物理 AMHS 放在 G3，将协议与过程控制集成放在 G5。本次任务将**行为级** AMHS、E84 交接及 EAP／GEM300 对象流程纳入 Gate 2。真实网络通信、完整 MES／RTD／MCS、生产 RMS、FDC 和 R2R 仍在本轮范围之外。现有 `FabTwin.Cli` 担任任务中称作 Runner 的组合根。物料以架构指定的 `FabTwin.Material` 作为唯一写入方。

## Gate 2.0 前置检查

- 工作区开始时没有 Git 元数据，Git 无法提供分支或未提交变更状态。没有假设存在分支或干净的 Git 工作树。
- 已核对架构三份文档、Contracts 和 Simulation 接口、配置模型、依赖约束和 Gate 1 测试。Gate 2 沿用现有的 Command、Fact、Reducer、仿真调度、非重入 EventBus、事务与回放。
- 基线命令 `dotnet test FabTwin.sln`，43 项通过，0 失败，0 跳过。详细基线和修复见[Gate 1 测试报告](gate1-test-report.md)。

## 项目和状态所有权

| 项目 | Gate 2 职责 | 产品项目依赖 |
| --- | --- | --- |
| FabTwin.Contracts | 仿真接口、物料转换端口、E84 设备端点、设备通信和配方校验接口 | 无 |
| FabTwin.Simulation | 虚拟时间、调度、原子提交、非重入通知和回放 | Contracts |
| FabTwin.Persistence | JSONL 批次和完整性校验 | Contracts |
| FabTwin.Material | Carrier 和 Wafer 的唯一物理位置、容量及预约 | Contracts |
| FabTwin.Equipment | 设备资源、加工与维护、E84 设备端、Carrier 验证及 CJ/PJ 权威状态 | Contracts |
| FabTwin.Amhs | 环线 OHT、Stocker、运输任务、E84 AMHS 端和实际位置恢复 | Contracts |
| FabTwin.Eap | Host 请求、响应、上报、投影和行为级故障注入 | Contracts |
| FabTwin.Cli | YAML 加载、模块组装与仿真场景入口 | 各模块 |

项目位于 `src/FabTwin.*`，测试位于 `tests/FabTwin.Tests`。Gate 2 增加独立业务契约，沿用 Gate 1 的处理器、调度器、归约器、JSONL 结构和提交机制。

## 主链路

```mermaid
sequenceDiagram
    participant R as Scenario Runner
    participant A as AMHS/OHT
    participant M as Material
    participant E as Equipment
    participant H as EAP Host
    R->>A: Stocker 到 LoadPort 搬运
    A->>E: E84 准备和握手
    A->>M: 预约、进入 OHT、确认到位
    A->>E: 完成交接或等待恢复
    E-->>H: Carrier 到位上报
    R->>H: E87 识别、槽图验证、访问许可
    H->>E: 延迟设备请求
    R->>H: 创建 PJ、创建并启动 CJ
    H->>E: 设备端校验并执行
    E->>M: 逐片移入和送回
    E-->>H: E90 位置及 Job 状态上报
    R->>A: 搬运回 Stocker
    A->>E: 校验安全卸载条件
    A->>M: 交接确认并释放预约
```

## 配置和运行

```powershell
dotnet test FabTwin.sln
dotnet run --project src/FabTwin.Cli -- gate2-run configs/scenarios/gate2_happy_path.yaml gate2-happy.jsonl
dotnet run --project src/FabTwin.Cli -- gate2-replay gate2-happy.jsonl
```

`gate2-run` 会创建 JSONL 文件。其他四个场景使用同一入口。YAML 使用固定块结构和兼容 JSON 的流式字段。`archetypesFile` 和 `toolsFile` 的相对路径以场景文件所在目录为基准。配方目录、设备资格和 Chamber 资格共同约束启动。可注入 `IJobRecipeValidator` 做补充校验。

| 行为 | 可执行能力 |
| --- | --- |
| Inline Processing | 多处理站可同时加工，由场景编排工位 |
| Cluster Tool | 多 Chamber 共享 Robot，部分故障时保留可用腔室 |
| Periodic Clean | 周期计数到期后禁止新加工，空腔保养计时后恢复 |
| Batch Furnace | 多 Carrier 凑批，同配方和容量校验，按定时与部分批策略执行，原槽位归还 |
| Consumable Sensitive | 按 Wafer 扣减寿命，限制可加工数量，显式保养后复位 |
| Wet Clean | 依次执行洗、漂、干，阶段间占用共享加工资源 |
| Setup Sensitive | 配方切换有独立 Setup 时间，匹配成功后才能加工 |
| Sampling Metrology | 指定槽位进站并量测，故障后按实际位置归还 |

## 当前边界

- 场景使用一台环线 OHT，每台设备最多一个执行中的 CJ。炉批装卸为教学行为，Inline 工位由场景编排。
- 周期清洁和耗材维护由场景发出服务命令。故障导致 CJ 终止时，仍在 Chamber 或 Robot 的 Wafer 需要明确处置。自动返工、报废和重新派工属于后续业务。
- Gate 2 支持 JSONL 全量回放。标准正文、互操作定义及实际信号时序的核验范围见 [SEMI 标准映射](standards-mapping.md)。
