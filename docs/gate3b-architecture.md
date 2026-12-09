# FabTwin Gate 3B 架构

Gate 3B 在 `FabTwin.Cim` 中扩展 MES 与 FIFO RTD。生产由已提交领域状态驱动，CLI 负责加载、组装和验收。现有 Gate 3A 的多车、MCS、实物交接、保管权和日志回放构成生产物流基础。[架构 V1.1](architecture-v1.1.md) · [ADR-006](architecture-decisions.md#adr-006mes-管路线rtd-管候选mcs-管搬运订单) · [Gate 3A 实施](gate3a-implementation.md)

## 模块边界

| 模块 | 权威职责 | Gate 3B 协作 |
| --- | --- | --- |
| MES | Lot、路线版本、工序访问、发布与 Hold、访问结算 | 管理输入、出入站运输和作业的关联，按有效证据推进 |
| RTD | 候选选择、资格、排名、破平与决策记录 | 在内核调度屏障读取资源；提交前复核 MES 版本与实际资格 |
| MCS | 运输业务订单及终态 | 通过现有订单入口接收需求，读 AMHS 进度并维护版本化业务证明 |
| AMHS | 车辆、交通许可、节点／轨段、运输执行、E84 交接 | 复用固定路由、仓储背压、原车恢复、取消和改派 |
| Material | Carrier 与 Wafer 的实际位置、预约及保管权 | MES 只读在库成员、槽图、所在货位和活动预约 |
| Equipment | 健康、资格、端口与 Chamber／Robot，PJ、CJ 及逐片加工 | 提供可信的资源筛选和完成证据 |
| EAP | Host 事务、延时链路、核验和设备观察 | 收到关联命令后按已有行为模型发起服务并记录响应 |
| Simulation／Persistence | 事件排序、原子事实批次、只读通知、JSONL、回放、快照 | 运行和回放复用现有注册、调度及持久化接口 |

```mermaid
flowchart LR
    CLI --> MES
    MES --> RTD
    MES --> MCS
    MCS --> AMHS
    AMHS --> Material
    AMHS --> Equipment
    MES --> EAP
    EAP --> Equipment
    Equipment --> Material
    Material --> Facts["已提交事实"]
    Equipment --> Facts
    MCS --> Facts
    EAP --> Facts
    Facts --> ReadView["内核只读视图"]
    ReadView --> MES
    ReadView --> RTD
```

图表达领域交互。编译依赖继续通过 Contracts 和组合根约束。CIM 内可以直接读取相邻子域公开的订单证据。RTD 的逻辑候选和正在执行的 Visit 关联不作为 Material 货位预约使用。跨域阶段涉及实物、端口和交通资源时仍由原权威模块提交。[项目边界](architecture-v1.1.md) · [现有跨域契约](../src/FabTwin.Contracts/Logistics/TransportDemand.cs)

## 最小跨域接口

| 所需信息或操作 | 复用入口 | 需要时补齐 |
| --- | --- | --- |
| Carrier／Wafer、槽图、活动预约 | Material 的 `Read(IReadView)` | 抽取仅包含读取的契约，供 MES 与 RTD 注入 |
| 创建运输与读取业务完成 | MCS 的 `mcs.request`、`McsModule.Read`、版本化 `TransportProgress` | MES 保存 Visit、运输目的和订单 ID 关联 |
| 设备资格、产能、端口可接收性 | Equipment 的公开读取方法、设备状态和既有验证 | 在 Contracts 中暴露窄只读候选投影，由设备实现资格和可用性的语义 |
| 核验和作业请求 | 现有 `EquipmentRequest`、`EquipmentServices` 与 `eap.send` | 用薄的 Host 适配接口提交请求、按 ID 查已提交事务。设备端仍执行现有命令验证 |
| 作业及逐片完成 | Equipment 的 PJ/CJ 权威状态、`JobObservation`、加工 Fact | 对 CIM 提供只读完工证据，绑定当前设备、CJ/PJ、配方、材料和实际加工运行 |

读取适配器优先返回既有共享记录。生产编排不会直接调用 Equipment 的 `Exchange`，以保留 EAP 延迟、重复与超时语义。设备 Host 投影可以协助推进核验阶段，完工则以 Equipment 和 Material 独立的权威状态核对。[Material](../src/FabTwin.Material/MaterialModule.cs#L24) · [设备通信契约](../src/FabTwin.Contracts/Gate2/EquipmentCommunication.cs) · [EAP 事务](../src/FabTwin.Eap/EapModule.cs) · [Equipment 作业](../src/FabTwin.Equipment/EquipmentJobs.cs)

## Lot、路线和 Visit

- Lot 固定引用产品、Carrier 和已校验的 Wafer 身份集合。接纳时检查 Wafer 均归属同一实体 Carrier。Material 继续独立维护逐片位置，Wafer 进入 Chamber 后仍属于同一 Lot。
- 工艺路线以 `RouteId + Revision` 固定，工序按显式顺序解释。Visit 固定关联 Lot、工序索引和尝试序号。Visit ID 用稳定数据生成，即使设备组和工序名重复也可以区分每次访问。
- Lot 生命周期维持 `Created → Released → WaitingDispatch / InProduction → Completed`，并支持 Hold、失败和取消的明确分支。核验、在途、加工、卸载作为 Visit 阶段或作业证据保存。Hold 阻止后续新派工，已开始的实物动作仍遵守保管权和设备联锁。
- 同一 Visit 的运输重试复用现有 MCS 订单语义或显式关联后续尝试。下一工序使用新的 Visit ID。已退出访问的结果即便确认到达，也无权结算当前访问。

## FIFO 与安全推进

FIFO 比较 `ReadySince、ReleaseTime、LotId、VisitId`。先检查释放、Hold、当前关联、实际物料与设备条件，再对合法候选选取配置内稳定设备 ID。缺资格、资源不就绪、目标满仓或不可达都会留下理由，后续可行候选可被考虑。同一逻辑执行不重复占用设备。`IDispatchPlanner` 在当前虚拟时点的相关外生事件和派生事件结算后提出命令。Handler 核对 Visit 预期版本、实际资格和目标准入，再提交决定及关联动作。[调度屏障](../src/FabTwin.Simulation/SimulationEngine.cs#L154) · [Material 预约验证](../src/FabTwin.Material/CarrierTransitions.cs#L16)

```mermaid
sequenceDiagram
    participant MES
    participant MCS
    participant AMHS
    participant EAP
    participant Device as Equipment
    MES->>MCS: 已派工 Visit 的运输需求
    MCS->>AMHS: 版本化运输执行
    AMHS-->>MCS: 实物交付、E84 清算和预约释放证据
    MCS-->>MES: 已提交完成，MES 核对 Material 到位
    MES->>EAP: 按关联 ID 作身份、槽图及访问核验
    EAP->>Device: 既有行为服务创建和启动 PJ/CJ
    Device-->>MES: 读取相同作业版本的权威逐片完成证据
    MES->>EAP: 请求释放 Carrier 访问
    MES->>MCS: 设备确认可卸载后安排出站
    MCS-->>MES: 实物卸载及交付证据
    MES->>MES: 原子结算当前 Visit 并创建下一访问或完成 Lot
```

工序正常完成要求当前 Visit 与订单、设备、配方、CJ/PJ、相关加工运行和 Wafer 成员一致，核验通过、逐片结果完整、无未处理失败、卸载成功、版本有效。运输到位、开工响应和加工完成各自仅满足其中一项。末访结算与 Lot 终态在同一事实批次提交。其他工序结算后，下一次调度根据已提交的结算创建新 Visit。加工失败或 EAP 超时可能把 Visit 留在明确 Hold 或待处理状态。对可恢复的在途和加工故障保留现有执行及剩余虚拟时间。已失败作业缺少合法续跑证据时保持 Hold。

## 版本和验收边界

为 Gate 3B 新增明确的配置与模型版本，沿用旧 Gate 2、Gate 3A CLI 入口和日志协议。Gate 3B 新日志由同一事实回放基础设施重建 MES／RTD 与已存在的领域状态。回放不调用 Planner 或领域命令处理器。排序只归一化无序配置；路线步骤和具有序列意义的外生输入保持语义顺序。生产和 KPI 以虚拟时钟为准，实际耗时仅记性能诊断。[现有运行入口](../src/FabTwin.Cli/Program.cs) · [运行与模型校验](../src/FabTwin.Cli/Gate2ScenarioRunner.cs) · [回放](../src/FabTwin.Simulation/SimulationReplay.cs)

本阶段设备与 E84、E87、E90、E40、E94 维持行为级能力。完整 RMS、领域快照续跑、复杂生产 RTD 与真实网络协议遵循 V1.1 的后续闸门。[标准映射](standards-mapping.md) · [开发路线](architecture-v1.1.md#开发与验收路线)
