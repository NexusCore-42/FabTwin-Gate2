# FabTwin 正式架构 V1.0

**状态：待确认**\
**审查日期：2026-12-07**

FabTwin 是面向 300 mm 晶圆厂的可复现离散事件数字孪生。V1.0 使用单写者内核、显式的 Command / Fact、统一逐片物料账本和本地可回放日志。Equipment、AMHS、CIM、过程控制和 EAP 按明确的状态所有权协作。交付形态为类库、命令行运行器、场景文件和自动化测试，范围内没有 Web API、数据库和 UI。

本架构依据当前聊天中的项目约束和前三轮研究。工作区和可访问的 Pages 未查到独立的原始架构文档，Google Drive 连接器当前未连接。新增裁决在[架构决策](architecture-decisions.md)中标注为待确认。上游证据与复用限制见[参考项目分析](reference-project-analysis.md)。下面的目录、契约和验收用例描述未来实现，本轮只落地三份研究文档。

## 1. 项目目录与依赖

~~~text
FabTwin/
├── FabTwin.slnx
├── global.json
├── docs/
│   ├── reference-project-analysis.md
│   ├── architecture-v1.md
│   └── architecture-decisions.md
├── src/
│   ├── FabTwin.Contracts/          # 标识、时点与时长、跨模块命令和事实、内核端口
│   ├── FabTwin.Simulation/         # Clock、FEL、事务、EventBus、随机流、调度屏障
│   ├── FabTwin.Material/           # Wafer、Carrier、库存位置和保管权账本
│   ├── FabTwin.Equipment/          # Tool、Chamber、LoadPort、Batch、加工、故障和维修
│   ├── FabTwin.Amhs/               # Topology、OHT、Stocker、Buffer、车辆与路段预留
│   ├── FabTwin.Cim/
│   │   ├── Mes/                    # Lot、Route、OperationVisit、生产 WIP
│   │   ├── Rtd/                    # 候选及排序策略
│   │   └── Mcs/                    # 搬运指令、交接协调及异常处理
│   ├── FabTwin.ProcessControl/
│   │   ├── Rms/                    # 配方版本、资格、参数边界和执行快照
│   │   ├── Fdc/                    # 过程采样、检测和分类
│   │   └── R2r/                    # 计量反馈、控制上下文和下一次参数建议
│   ├── FabTwin.Persistence/        # JSONL、快照、记录校验和回放读取
│   ├── FabTwin.SecsGem/            # 通信会话、Item 编解码适配、报文关联
│   ├── FabTwin.Eap/                # Host、设备接口配置、业务编排、投影和对账
│   ├── FabTwin.Equipment.SecsGem/  # 独立设备端接口、E84 信号适配、Fact 转报告
│   └── FabTwin.Cli/                # 组合根、运行／回放／对比命令
├── scenarios/
│   └── acceptance/                # FabTwin 自建、可提交的合成验收场景
└── tests/
    └── FabTwin.Tests/              # Architecture、Kernel、Domain、Replay、Protocol、Integration
~~~

箭头从引用者指向被引用者。CLI 是唯一生产组合根。测试可引用被测模块。`Contracts` 只保留公开标识、消息和值类型及内核端口，模块内部实体和存储留在各自项目。

~~~mermaid
flowchart LR
    CLI["FabTwin.Cli"]
    Contracts["FabTwin.Contracts"]
    Simulation["FabTwin.Simulation"]
    Material["FabTwin.Material"]
    Equipment["FabTwin.Equipment"]
    Amhs["FabTwin.Amhs"]
    Cim["FabTwin.Cim<br/>MES · RTD · MCS"]
    Control["FabTwin.ProcessControl<br/>RMS · FDC · R2R"]
    Persistence["FabTwin.Persistence"]
    SecsGem["FabTwin.SecsGem"]
    Eap["FabTwin.Eap<br/>Host"]
    Endpoint["FabTwin.Equipment.SecsGem<br/>Equipment endpoint"]
    Secs4Net["Secs4Net"]

    CLI --> Contracts & Simulation & Material & Equipment & Amhs & Cim & Control & Persistence
    CLI --> SecsGem & Eap & Endpoint
    Simulation & Material & Equipment & Amhs & Cim & Control & Persistence --> Contracts
    Eap & Endpoint --> Contracts & SecsGem
    SecsGem --> Secs4Net
~~~

`Equipment`、`Amhs`、`Cim`、`Material` 和 `ProcessControl` 同层，通过契约和组合根协作。运行时 Equipment 端点可以调用设备命令入口，编译时只依赖共享契约。`Simulation` 不引用持久化实现或任何领域模块。JSONL 适配由组合根注入。网络与进程内两种运行模式共用业务命令，网络适配器只在选用协议模式时启动。

## 2. 模块职责与状态所有权

| 模块 | 权威状态和职责 | 输入与输出 |
| --- | --- | --- |
| Simulation | 仿真时钟、FEL、序号、随机流、提交和调度屏障，执行工作由它串行推进。 | 接收有序命令，提交完整 Fact 批次，驱动投影、日志与回放。 |
| Material | Wafer 和 Carrier 身份、Wafer 唯一位置、载具保管权、位置占用和终态清单。 | 校验注册、移动、交接与退出意图，生成物料事实。 |
| Equipment | Tool、Chamber、LoadPort、机内物料处理、加工执行、批次、计时器、故障和 PM。Port 与 Chamber 的材料占用由 Material 提供。 | 校验设备能力和加工前置条件，执行加工、暂停、恢复、卸载，发布设备结果。 |
| Amhs | 有向轨道、控制区、OHT 运动和状态、路线及交通资源预留、物理搬运执行。Stocker 和 Buffer 的实际货位占用由 Material 提供。 | 受理 MCS 搬运单，选择车辆与轨道，报告取货、到达、交接和阻塞。 |
| CIM / MES | Lot、产品、路线版本、工序访问、Lot 生命周期、生产放行、Hold 与 WIP 口径。 | 下达投片、Hold 和工序执行意图，按已提交的加工和卸载结果推进路线。 |
| CIM / RTD | 可替换的生产派工策略、候选资格视图和排序规则。 | 读取资格、Lot、设备、配方与到料视图，提出 Lot／工具候选。设备在接受时复核。 |
| CIM / MCS | 搬运单身份、业务优先级、来源／目的意图、交接协调和异常升级。 | 将物料请求转成订单，跟踪 AMHS 执行结果。车辆、轨段和物理移动由 AMHS 执行。 |
| ProcessControl / RMS | 批准的 Recipe 版本、内容摘要、设备及腔体资格、参数限制与执行快照。 | 发布／停用版本，向作业返回可校验的固定配方版本和参数。 |
| ProcessControl / FDC | 按执行 ID 关联的过程样本、版本化规则、故障证据和检测结果。 | 生成检测／分类事实，按配置提出 MES Hold 或设备联锁命令，处置方各自校验和提交。 |
| ProcessControl / R2R | 按产品、步骤、设备／腔体与控制策略定义的控制上下文、计量结果、控制器状态及建议。 | 接受已确认、去重且符合时效的计量，给后续执行提出参数。经 RMS 约束校验，开工时冻结。 |
| Eap | Host 会话、机台接口配置、业务命令关联、设备可观测状态、重连对账。 | 映射 GEM 与 GEM300 报文，产生类型化输入或 Host 投影。通信确认与实际执行结果分别记录。 |
| Equipment.SecsGem | 设备侧会话与协议对象及其映射。 | 校验设备端消息，送入领域命令，按设定订阅输出报告。E84 信号适配为独立端口，设备端业务执行服从同一内核。 |
| Persistence / Cli | 本地日志和快照持久化，运行配置、组装和命令行输出。 | 读写规范化记录与校验值，支持运行、回放、续跑和结果比较。 |

## 3. 核心接口与实体

接口为语言层设计签名，类型名可在确认后按仓库约定实现。映射为 `EquipmentId` 等强类型标识。公开接口返回只读视图、不可变 DTO 或明确的处理结果。

| 契约 | 语义 |
| --- | --- |
| `ISimClock.Now : SimTime` | 只读仿真时点。`SimTime` 与 `SimDuration` 分别封装 `long` 微秒。统一在输入边界换算，正时长不足一个单位时向上量化。拒绝负持续时间、过去时间和溢出。 |
| `ISimulationRunner.RunNext() / RunUntil(SimTime)` | 单写者推进。`RunNext` 无事件时返回空且时钟不动。`RunUntil(T)` 执行所有时间 ≤ T 的工作及同刻派生事件。下一事件超过 T 或 FEL 为空时，若需将时钟推进至 T，通过可回放的内核提交记录。 |
| `ICommandIngress.Submit(CommandEnvelope)` | 外部命令的唯一入口。验证来源及幂等 ID，生成运行内入站次序。网络到达顺序在准入边界落盘。实时网络回调只提交输入。 |
| `ICommandHandler<T>.Plan(T, IReadView, ITransitionDraft)` | 每类命令只有一个主处理器。通过草稿提出变更意图、不可变事实与后续命令。在成功提交前，处理器和校验器无对外副作用。 |
| `ITransitionParticipant.Prepare(intent, draft)` | 在同一事务工作视图上校验并生成各自所有领域的 Fact。原子协调涉及 Equipment、Amhs、Material 等多个参与者。只有 Material 可产生物料位置或保管权的权威事实。 |
| `IStateReducer.Apply(Fact, state)` | 纯状态更新。每个模块对自己的状态归约。在线执行和状态回放复用同一归约；观测者使用已提交读视图。 |
| `ISimScheduler.ScheduleAt/After(Command, due)` | 只注册本事务中的后续命令，由内核提交时分配次序。取消通过事件 ID 或执行版本表示，可持久化。 |
| `IEventBus.Publish(FactDraft) / Subscribe(FactBatch)` | Publish 追加到活跃事务草稿。提交之后才通知观测者，订阅者按固定顺序读完整批次。业务派生由事务内纯规则或内核屏障生成，持久化进调度变更。 |
| `IMaterialLedgerView.GetLocation / GetCustody / CheckOccupancy` | 查询统一账本。任何模块可读取，物料写入经 Material 参与者判定并由归约持有。 |
| `IDispatchPolicy.Rank(DispatchView) / ITransportPolicy.Choose(TransportView)` | 纯、可替换策略。RTD 排 Lot／工具候选，AMHS 选车及路线，MCS 给搬运订单及优先级。策略版本和排序规则进入运行清单。 |
| `IRecipeResolver.Resolve(RecipeRequest) / IRunToRunPolicy.Propose(ControlContext)` | RMS 返回已授权的精确版本、内容摘要和参数范围。R2R 给候选调整，设备开工时复核并绑定执行参数快照。 |
| `ICommitJournal.Append(CommitRecord) / ISnapshotStore.Save/Load` | 文件实现遵守提交顺序、持久化和恢复协议。快照保存规范化状态和恢复位置。 |
| `ISecsSession.SendPrimary / ReadPrimary / TryReply`、`ICarrierHandoffPort` | 前者位于通信适配器，后者表示 E84 设备端与 AMHS 的握手和结果。内核只见类型化输入与事实。 |

| 实体和值 | V1.0 最小模型 |
| --- | --- |
| `Wafer`、`Lot`、`OperationVisit` | Wafer 有稳定 ID、当前 Lot 关系和账本位置。Lot 持有产品、路线版本、优先级、释放与交期。Visit 含原工序 ID、访问 ID、工序索引和尝试次数。路线重入和返工建立新访问，保留前序历史。 |
| `Carrier`、`WaferLocation`、`CarrierLocation` | Carrier 有唯一 ID 和槽位容量。活动 Wafer 位于一个载具槽位或一个设备内部位置。终态 Wafer 退出物理占用索引。Carrier 位置含 OHT 载位、Stocker 槽、Buffer、设备端口／机内货位及场景边界。Carrier 移动时，箱内 Wafer 的槽位关联保持。 |
| `Equipment`、`Chamber`、`LoadPort`、`Batch`、`ProcessingRun` | Equipment 有资格、整机健康、运行可用性与维护状态。Chamber 有独立资格、健康与执行状态。Port 有独立握手状态。Batch 固定配方及成员，ProcessingRun 有执行 ID、版本、输入成员、Chamber、开始时间、剩余处理时间和结束理由。 |
| `TrackSegment`、`OhtVehicle`、`StorageSlot`、`TransportOrder`、`TransportExecution`、`HandoffSession` | 有向轨段和控制区带占用约束。车辆有位置、有效版本、载位和故障。订单表达业务搬运目标，执行记录车辆及预留。HandoffSession 关联物料、角色、方向、端口、实际到位、超时与完成证据。 |
| `ProcessJob`、`ControlJob` | PJ 关联设备、明确的材料范围、配方快照和执行结果。CJ 持有有序 PJ 关联、开始条件、控制动作及每个 PJ 的结果。合法状态转换以接口配置和设备规则定义。 |
| `RecipeRevision`、`RecipeSnapshot`、`ProcessSample`、`FaultAssessment`、`MetrologyResult`、`ControlProposal` | 固定版本和内容摘要，样本关联执行与腔体。计量有样本 ID、产生及接收次序。模型和处置策略有版本。控制建议带适用上下文、来源、有效期、参数变化和审批结果。 |

## 4. 内核、事件模型与非重入发布

### 4.1 时间和全序

FEL 使用 .NET `PriorityQueue`，键为 `(SimTime, Delta, Phase, Sequence)`，逐列升序。`Sequence` 是运行内生成的唯一 `long`，使用溢出检查。`Delta` 是同一仿真时点内的因果轮次。未来时点的首批工作进入第 0 轮，同刻派生工作进入下一轮，外部输入也只能进入尚未开始的时点或轮次。`Phase` 属于事先定义的物理阶段，约定同一轮内先结算已经到期的完成和交接，再应用资源可用性变化，之后处理其余领域命令。零时长事件只能通过调度推进轮次。只有当前时点的变更及派生已稳定，才在屏障后按固定顺序评估待派资源和运输。每次接受派工前重新验证状态，派工产生同刻工作时先处理其影响，再继续派工。故障生效时，已到期执行可结算，新的开工仍受设备状态约束。

单时点工作设事件和轮次限额。超限时停在提交边界并输出最近因果链。无可执行工作但仍有未完成 WIP 时，运行结果明确区分等外部输入、受限容量等待和已检测到的循环等待。FEL 入队及出队为 O(log n)，窥视为 O(1)。定时取消可按事件身份及执行版本失效，失效项较多时按确定性规则重建。数组堆、有限队列和增量统计优先于每步扫描全模型或保留全量实体历史。[.NET PriorityQueue 的排序约定](https://learn.microsoft.com/en-us/dotnet/api/system.collections.generic.priorityqueue-2)

### 4.2 Command、Fact 和提交

| 记录 | 必备字段与语义 | 代表性名称 |
| --- | --- | --- |
| Command | `CommandId`、类型／模式版本、时间键、目标、来源、`CausationId`、业务关联 ID、预期实体或执行版本、载荷。表示有待校验的意图。拒绝和重复处置写入提交结果。 | `AdmitLot`、`ReserveTool`、`RequestTransport`、`CompleteCarrierHandoff`、`StartProcessJob`、`PauseProcessing`、`RequestLotHold`、`ProposeRunParameters`。 |
| Fact | 类型／模式版本、`FactId = (CommitSeq, FactIndex)`、仿真时间、主体 ID、归属模块、原因、关联 ID、载荷。描述已发生的状态转换。 | `WaferRegistered`、`WaferMoved`、`CarrierCustodyTransferred`、`BatchCommitted`、`ProcessingPaused`、`ProcessJobCompleted`、`VisitCompleted`、`FaultDetected`、`RecipeSnapshotBound`。 |
| CommitRecord / FactBatch | 触发命令、处理结果、前状态版本、新状态版本、有序 Fact、FEL 变更、需恢复的随机和内核状态变化。接受外部输入或记录时钟推进时允许 Fact 为空。 | 入站提交、事件提交、边界／调度提交。三个种类共用一个严格单调的提交序列。 |

每次执行按如下顺序完成。读取已提交视图，准备命令和参与者草稿，校验所有前置条件及跨域不变量，持久化一个完整提交，再一次性使版本、FEL 变更和 Fact 批次可见。参与者声明提交后可直接应用的变更，发布前不触发通知。业务拒绝可提交一条无 Fact 的结果并消费该命令。若事务自身失败，整批草稿和暂存的调度、随机流变化一并丢弃，内核停在最近提交边界。权威领域状态通过 Fact 归约得到，调度器变化另记内核收据。

`Publish` 只追加草稿。引擎在提交完成后排空通知队列，拒绝递归 `Run` 和递归排空。观测订阅者只读已提交版本。因某个 Fact 必须产生的确定性后续命令在该事务的准备阶段生成并写入同一提交，或由可恢复的屏障状态产生。这样订阅者故障、重启或遥测开关均不会改变业务下一步。晚到的计时事件、遥测和命令通过执行版本、输入身份与当前状态校验。

## 5. 关键不变量与业务流程

### 5.1 Wafer 与 Carrier 守恒

在每次有效提交后，`初始 Wafer 数 + 已准入新 Wafer 数 = 厂内活动 Wafer 数 + 良品退出数 + 报废数 + 其它终态退出数`。以上集合按 Wafer ID 两两不交，公式也按 ID 集合核验。待准入需求尚未生成实体。已加工但仍在厂内、运输中、Hold、返工和隔离的 Wafer 都计入活动集合。任何输出或报废都需有明确终态事实。基础场景保持 Lot 成员稳定。若以后支持拆并批，变更的是归属关系和谱系，实体 ID 与守恒检查继续适用。

每片活动 Wafer 恰有一个合法位置，每个独占位置最多一片。每个活动 Carrier 恰有一个保管方，每个独占载具货位最多一箱。预留不改变实体位置。实际交接一次性释放来源、占用目标、变更保管权并清结该次预留。移动 FOUP 时由容器位置推导晶圆的物理所在，无需逐片复制移动记录。槽图、传感器数据、EAP 投影和 WIP 汇总从权威事实生成视图。发现外部观测与账本不一致时保留差异，通过校验和对账修正。

### 5.2 Equipment、Chamber、Batch 和故障

设备、腔体、端口各有独立状态轴。健康、运行与可接收性单独表达。腔体故障使该腔体停用或暂停，整机故障按设备配置联锁相关腔体与端口。挂起的完成事件用执行版本作废，活动原因全部解除才可恢复。恢复继承剩余时长和已绑定配方，配置要求中止或报废时走显式命令与 Fact。相同的执行版本最多确认一次完成。

Batch 在允许的产品、工序、配方、容量和资源资格下组装，区分候选、预留、成员实到、开批、加工结束与卸载。固化成员和配方后再开批，每个成员只被一个活动执行持有。设备报告加工成功后，MES 等待配置要求的卸载或物料可释放事实，再为对应 Visit 推进路线。默认 CQT 超时产生异常事实和 Hold 请求，返工或报废仅由场景的显式规则触发。

### 5.3 AMHS、OHT 与端口交接

AMHS 在有向轨道上以固定的最短可行路径与破平规则运行。V1.0 采用控制区／轨段容量和近端车辆策略，模拟空驶、取货、载货、放货、等待、路线失效和故障。MCS 只指定运输意图和业务优先级。物理执行先校验取货来源、目标可收货位和车辆，再分段占用轨道或控制区。目标预留或交接条件丢失时，已装车载具仍由车持有，经过受控恢复或明确处置才能转移。有限 Stocker、Buffer 和端口会反馈背压。

E84 协调物理交接准备、执行、完成与超时，中途中止保留最近确认的保管权。E87 维护设备对载具 ID、槽图、访问许可的视图。物理到位可以先发生，身份与槽图校验晚到或失败时，CIM 和 Equipment 仍应阻止开工。

### 5.4 RMS、FDC 和 R2R

开工时将 Recipe ID、版本、摘要、资格及有界参数绑定到执行快照。RMS 停用版本阻止后续启动。现有执行按明确的继续、暂停或中止策略处理。缺失版本、内容不符或参数越界时产生拒绝或 Hold，避免临时切换到未知配方。

FDC 在运行中按稳定采样序号收集和归类数据。过程告警和产品处置分别用事实与命令记录。R2R 接收经确认的计量结果，按执行版本、样本身份、控制上下文与时效筛选，给下一次符合条件的执行提出有界参数。迟到、重复、缺测或不合格数据按显式策略处理，进行中的 RecipeSnapshot 保持不变。R2R 输出及审批结果可回放，控制器不读取墙钟。外部计量或模型输出进入内核前流经同一输入准入。

## 6. JSONL、Snapshot 和 Replay

1. **日志格式。** UTF-8 无 BOM，单写者，每条完整记录单行并以 LF 结束。RunManifest 含场景与初始快照哈希、内核与模式版本、时钟单位、策略／模型／配方版本、随机算法版本、主种子与流派生方式。每条提交记录触发信封、提交序号及结果、Fact、队列变更、输入游标和可恢复的随机流变化。哈希链包含前条哈希和当前规范化载荷。序列化固定字段顺序、键排序、整数及定量数值表示。墙钟耗时、线程号、运行实例 ID 和遥测跟踪 ID 留在诊断输出。
2. **持久化。** 先追加完整提交，并达到约定的文件刷新边界，再公开新状态。I/O 结果不明时停止推进，通过校验有效记录判定恢复位置。只将最后一段缺 LF 的不完整记录作为可忽略尾部。完整行校验失败、内段损坏、缺号或身份冲突应报错。提交后面向外部的输出按业务或批次 ID 去重。离线回放屏蔽发送动作。[JSON Lines 格式](https://jsonlines.org/)
3. **快照。** 在有效提交边界保存领域权威状态、FEL 有效项的排序键、已取消或版本索引、同刻待结算工作、下一序号、时钟、随机流状态和输入游标。保存对应 `CommitSeq` 和链哈希。快照写完并校验后发布，恢复时对齐同一日志前缀。派生索引按规范重建。
4. **回放方式。** 状态回放仅应用 Fact。快照续跑恢复领域及内核状态后继续调度。重新执行以固定 RunManifest 和已记录入站次序为输入，运行同一规则，逐批比较规范化结果。通过标准是批次、Fact 顺序、载荷、因果链以及终态和待执行状态一致。
5. **随机与性能。** 随机算法及版本固定，按场景、模块、实体、用途派生流。记录外生投片、故障、计量输入及准入顺序。确定性路径不依赖字典遍历、异步回调到达顺序或日志开关。分开测量内核、持久化和遥测成本，报告事件吞吐、每事件分配量、FEL 峰值与失效比例。

## 7. 第三方依赖清单

| 依赖 | 用途与边界 | 采用决定 |
| --- | --- | --- |
| .NET 10 LTS 与平台库 | `PriorityQueue`、`System.Text.Json`、文件流、SHA-256、命令行基础能力。实施时通过 `global.json` 锁定已验证的 SDK。 | V1.0 基线。工作区暂未写入 SDK 配置。[.NET 支持策略](https://learn.microsoft.com/en-us/dotnet/core/releases-and-support) |
| Secs4Net（MIT） | 只在 `FabTwin.SecsGem` 接入 E5、E37.1 通信。候选发行包 `3.0.1`，待闸门 5 通过独立回环、T3/T8、连接代次与池化消息测试后锁定。 | V1.0 唯一拟引入的外部运行包，用于协议模式。固定源码结论与发行包验收分别记录。[NuGet 3.0.1](https://www.nuget.org/packages/Secs4Net/3.0.1) |
| xUnit（Apache-2.0）、测试 SDK／Runner | 自动化测试和场景验收。`xunit 2.9.3` 为候选，SDK 与 Runner 按确认后的工具链一起固定。 | 测试依赖。[NuGet xUnit 2.9.3](https://www.nuget.org/packages/xunit/2.9.3) |
| 第三方框架与数据 | SNA、O2DESNet、其余研究仓库、求解器与研究数据。 | 设计证据。V1.0 的内核、域模型和合成场景由 FabTwin 实现。授权未确认的 SMT2020／SMAT2022 数据、拓扑及检查点不进入仓库。[第三方数据限制](reference-project-analysis.md) |

## 8. 标准映射

修订号是 2026-12-07 查见的 SEMI 公开目录版本。机台配置单独声明实际适用版本。V1.0 仅对列出的场景及独立报文样本验收。

| 标准与查见修订 | 归属与 V1.0 验证范围 |
| --- | --- |
| E5-0725，SECS-II | SecsGem 适配层。检查 Item、S/F、W-bit、方向、数据类型、消息体结构和独立编解码向量。[SEMI E5](https://store-us.semi.org/products/e00500-semi-e5-specification-for-semi-equipment-communications-standard-2-message-content-secs-ii) |
| E37-0222、E37.1-0819，HSMS／HSMS-SS | 通信适配层。验证 TCP 会话、Select、Linktest、分段接收、重连、数据与控制事务超时。通信超时使用通信时间。[SEMI E37](https://store-us.semi.org/products/e03700-semi-e37-high-speed-secs-message-services-hsms-generic-services) |
| E30-0526，GEM | EAP Host 与设备端的通信／控制状态、状态变量、事件报告、告警、远程命令及配置支持的配方访问。[SEMI E30](https://store-us.semi.org/products/e03000-semi-e30-specification-for-the-generic-model-for-communications-and-control-of-manufacturing-equipment-gem) |
| E84-0823，Carrier Handoff 并行 I/O | Equipment LoadPort 与 AMHS 交接端口。验证准备、执行、完成、超时与中止的时序及联锁。V1.0 验收模拟信号或等价输入协议，实体布线及机台互通按具体接口另验。[SEMI E84](https://store-us.semi.org/products/e08400-semi-e84-specification-for-enhanced-carrier-handoff-parallel-i-o-interface) |
| E87-0726、E87.1-0726，Carrier Management | Equipment 与 EAP。覆盖所选机台的 Carrier 识别、端口绑定、槽图校验、访问许可和卸载。CarrierAction 的 `S3F17/F18` 可作为接口样本的一部分。[SEMI E87](https://store-us.semi.org/products/e08700-semi-e87-specification-for-carrier-management-cms) |
| E90-0726、E90.1-1125，Substrate Tracking | Material、Equipment 与 EAP。覆盖逐片身份、位置对象和位置／加工状态变更，接口样本可包括 `SubstLoc` 属性查询。[SEMI E90](https://store-us.semi.org/products/e09000-semi-e90-specification-for-substrate-tracking) |
| E40-0226、E40.1-0226，Process Job | Equipment 执行，EAP 编排与投影。覆盖配置支持的创建、开始、暂停／恢复、终止、完成与结果报告，独立样本包含如 `S16F11/F12` 的服务。[SEMI E40](https://store-us.semi.org/products/e04000-semi-e40-specification-for-processing-management) |
| E94-0226、E94.1-0226，Control Job | Equipment 执行，EAP 编排与投影。覆盖 CJ 创建、有序 PJ 关联、开始、停止和结果聚合，创建样本可用 `S14F9/F10` 对象服务。[SEMI E94](https://store-us.semi.org/products/e09400-semi-e94-specification-for-control-job-management) · [公开 Host 用例](https://semilate.com/host-scenarios/) |
| E39-1218（0124 重新批准），Object Services | 作为 E90／E94 等配置选定服务的对象接口参考。具体对象类型、属性和消息体由该版本及机台配置锁定。[SEMI E39](https://store-us.semi.org/products/e03900-semi-e39-specification-for-object-services-concepts-behavior-and-services) |
| E42-0704（Inactive）、E170-0520，Recipe Management 参考 | RMS 规范配方身份、授权、版本及完整性。V1.0 验收本地配方模型与选定的 E30 配方消息，E42 为历史参考，E170 为接口和安全基础参考。[SEMI E42](https://store-us.semi.org/products/e04200-semi-e42-recipe-management-standard-concepts-behavior-and-message-services) · [SEMI E170](https://store-us.semi.org/products/e17000-semi-e170-specification-for-secured-foundation-of-recipe-management-system-sforms) |
| E133-0524，APC 系统接口参考 | FDC／R2R 与设备数据、计量和配方之间的职责参考。V1.0 验收本地无状态或显式状态的策略、联锁和参数限制。[SEMI E133](https://store-us.semi.org/products/e13300-semi-e133-specification-for-automated-process-control-systems-interface) |

## 9. 五道开发闸门与验收标准

闸门按顺序通过。每道闸门须保留固定输入、执行命令、断言与输出摘要供重跑。此处是未来的验收标准。

| 闸门 | 进入范围 | 通过标准 |
| --- | --- | --- |
| **G1　确定性内核与恢复** | Contracts、Simulation、本地日志／快照最小实现和 CLI 测试入口。 | ① 乱序入队按键执行。同刻顺序、零延迟派生、终点前、恰等于终点、越过终点和 FEL 为空均有测试。② A 提交且整批对外可见后才执行派生的 B。订阅者故障不改变业务提交，失败事务保留原状态、队列及随机流。③ 有效日志可回放。模拟中途截断、追加后公开前崩溃和完整行损坏，恢复行为符合约定。④ 同一固定场景同进程、独立进程、遥测开关、快照续跑均得到同一提交链、因果链及可续跑状态摘要。⑤ 依赖测试确认生产项目图无环。 |
| **G2　逐片守恒与设备执行** | Material、Equipment 和 RMS 最小配方注册。 | ① 场景含 25 槽 FOUP、独立双 Chamber 和一次多 Lot 合批。每次提交后逐片 ID、当前位置、货位唯一、总量与终态守恒全部通过。② 重复占槽、非法转移、配方不符、缺批成员和重复完成均无部分提交。③ 单腔故障期间另一腔仍可按配置工作，整机故障执行联锁。多原因故障恢复保留剩余时长并且旧计时事件无法重复完成。④ 配方版本、资格、参数摘要随执行冻结，可回放到相同状态。 |
| **G3　物理搬运与 E84 交接** | AMHS、CIM/MCS、虚拟 E84 端口。 | ① 固定场景含两台 OHT、共享控制区、有限 Buffer、Stocker 和两个设备端口，覆盖空驶、取放和跨 Bay 移动。逐提交断言无重复占轨、无目的货位溢出和无重复保管权。② 满仓产生可观察背压，资源释放后可恢复。③ E84 成功、超时、中途取消、载货故障和目标失效均能验证保管方及预留，失败不产生虚假交接完成。④ 相同固定输入的搬运、保管权及阻塞事实可重放。 |
| **G4　MES／RTD 全厂闭环** | 初始 WIP、投片、重入路线、RMS 资格、派工与搬运协同。 | ① 自建场景至少两类 Lot，至少一条路线包含 12 步或更多工序、多次访问同一设备组，并包含换方、批处理、CQT Hold 或显式返工。工序访问 ID 无重复，路线只从已提交结果推进。② 固定输入跑 FIFO 和 CR，有记录的候选、拒绝原因与破平规则，分别报告 WIP、吞吐、周期时间和阻塞时间。同一策略重跑得到相同日志。③ 复现入口八个位置各被两种产品占四个、每种需五个才能开批的情形。系统应在准入时避免该状态，或明确诊断等待与可行处置，始终通过逐片守恒。④ 完成场景包含同刻到料和停机，无错误开工或丢失的 WIP。 |
| **G5　EAP、GEM300 与过程控制集成** | 可选 HSMS 适配、EAP Host、独立设备端、RMS／FDC／R2R 闭环。 | ① 用独立报文样本或独立对端验证 E5、E37.1、E30 及所选 E87、E90、E40、E94 的至少一条成功链和一条失败链。涵盖 T3、T8 预期行为、错误方向、迟到／重复回复和重连对账。超时不导致重复搬运或重复开工。② E84 交接、E87 验证、E90 逐片位置、E40 执行、E94 多 PJ 汇总走通，槽图不符和 PJ 失败按配置产生拒绝或处置。③ FDC 告警按策略进入 Hold／联锁，R2R 对后续运行给出有界建议，重复／迟到计量或参数越界结果可验证，进行中的 RecipeSnapshot 不变。④ 进程内模式和 HSMS 联调模式在相同的已记录仿真输入与有效时点下产生相同的领域事实和状态摘要，通信墙钟数据仅出现在协议诊断中。 |

架构确认后，从 G1 开始按顺序实施。
