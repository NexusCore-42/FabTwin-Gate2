# 10　目标架构与接口

建议在现有 .NET 模块化单进程中按读写权限演进。表内是逻辑责任，可落在同一项目。无新增消息中间件、数据库或部署单元前提。成本为一人熟悉代码后的首个可验证切片估计，S 为 1–3 人日，M 为 4–8，L 为 9–20，外部标准授权与现场联调另计。不同切片有重叠。

## 图 2　推荐架构

```mermaid
flowchart TB
 UI[Workbench] -->|受控意图| R[Run Coordinator]
 SC[Scenario / Fault Plan] --> R
 X[外部适配器] --> P[协议和时钟边界]
 P --> R
 R --> K[DES Kernel]
 K --> B[同一读版本上的领域计划]
 B --> MES[MES / RTD]
 B --> MCS[MCS / Fleet]
 B --> DEV[设备 / 物料]
 B --> H[EAP / 观察状态]
 MES -->|只读可知信息| H
 B --> C[原子提交]
 C --> J[JSONL / Checkpoint]
 C --> D[Reducer]
 D --> K
 C --> A[只读审计与投影]
 A --> UI
 A --> V[Three Renderer]
 C -->|允许外发的观测| P
```

|逻辑模块与归宿|输入 → 输出与接口建议|依赖与唯一所有权|优先测试|成本|
|---|---|---|---|---|
|Domain Core，留 Contracts 和领域内规则|ID、版本、命令 → Fact 或 Reject，Plan(view,draft)|仅值类型和契约，无全局可变对象|重复、非法迁移、序列化兼容|S|
|Simulation Kernel|Submit、Step、RunUntil → Commit|只依赖端口，独占时钟、队列、随机流、提交序号|同刻调度、预算、重入|S|
|Run Coordinator，抽离 CLI|ScenarioSpec、控制命令 → RunHandle、状态、Checkpoint|装配内核和存储，持有会话生命周期，单写者|暂停、恢复、切换运行隔离|M|
|Scenario 与 Fault Plan|有版本 YAML、注入条件 → 定时命令|依赖契约，只拥有计划和来源，禁止直接改设备|过时、同刻、重复注入|S|
|Material Tracking|Transfer、Reserve、Release → 带版本的物理位置与 custody|拥有片、容器、占位和租约，消费设备和搬运意图|交换、冲突、失败保管|M|
|Equipment Behavior|设备命令、传感输入 → 操作和报告|拥有端口观测、PJ/CJ、机械手、腔和作业进度，经 Material 移动|部分加工、并腔、故障恢复|L|
|MES 与配方快照|发布、清单、观察、交付 → Visit、派工需求、Hold 与处置|拥有生产成员关系、预期槽图、路线版本和工单引用。RMS 初期只保存不可变内容摘要|换槽、重入、错版、迟到确认|M|
|Scheduling Engine，留 RTD|候选和资源投影 → Propose(ticket,reason)|无实物写权，策略版本和决策记录归 MES|稳定排序、提交重验、最大等待|M|
|MCS|运输需求、进度 → Order、重试授权|拥有订单、执行代次，依赖物流端口|退役执行迟到、取消、实际交付|S|
|AMHS|Order、拓扑、占用 → Route、Permit、交接意图|Fleet 拥有车与交通许可，Material 拥有载具|加权反例、闭环等待、载货故障|M|
|EAP Emulator|请求与设备报告 → Receipt、HostObservation|独占事务、超时、去重与所知状态，不可读取 EquipmentJobs|丢失、乱序、查询对账|M|
|协议与外部适配器|经核验 profile、外部帧 ↔ 类型化请求和观测|只拥有会话、编码、方向和时间映射。E84 信号单列|独立向量及模拟对端，断链再接|L|
|Event Store，留 Persistence|Commit → Append、ReadAfter、Restore|拥有不可变日志、摘要链、快照，依赖契约|截尾、损坏、错场景、版本迁移|M|
|Observability 与审计|Commit → Check、QueryTrace、指标|只读完整真值和所知，派生索引可重建|移除一个关键事实应检测到差异|M|
|Digital Twin Renderer|Frame、几何映射 → 画面与选择意图|仅拥有相机、插值、图层|快进、跳转、离屏恢复、缺证据|M|
|Engineering Workbench|运行投影、用户动作 → 选择、查询、受控命令|仅拥有 UI 状态，依赖 Coordinator 和投影，区分只读运行|错误切换、逐提交定位、键盘操作|M|

## 图 3　核心对象关系（目标）

```mermaid
erDiagram
 FAB ||--o{ BAY : contains
 BAY ||--o{ EQUIPMENT : groups
 EQUIPMENT ||--o{ LOAD_PORT : has
 EQUIPMENT ||--o{ CHAMBER : has
 EQUIPMENT ||--o{ ROBOT : has
 LOT ||--|{ MEMBERSHIP : records
 WAFER ||--o{ MEMBERSHIP : participates
 WAFER ||--|{ PLACEMENT : history
 LOCATION ||--o{ PLACEMENT : receives
 CARRIER ||--|{ SLOT : defines
 SLOT ||--|| LOCATION : represents
 CARRIER ||--o{ CUSTODY : handedOver
 CUSTODY }o--|| HOLDER : assigned
 ROUTE_REVISION ||--|{ OPERATION : defines
 OPERATION ||--o{ VISIT : realized
 LOT ||--o{ VISIT : undergoes
 VISIT ||--o{ ORDER : requires
 VISIT ||--o{ CONTROL_JOB : links
 CONTROL_JOB o|--|{ PROCESS_JOB : schedules
 PROCESS_JOB }o--|| RECIPE_REVISION : uses
 PROCESS_JOB ||--o{ RUN : executes
 RUN }o--o{ WAFER : processes
```

PLACEMENT、MEMBERSHIP、CUSTODY 采用有效起止提交，当前有效物理位置唯一。LOCATION 还包括机械手、腔等，SLOT 仅是其中一类。HOLDER 可为 Stocker、OHT、端口。FOUP 是载具类型。运行与片多对多支持批处理。图表达正常关联，失败尝试另以 attempt 和版本保留。

## 图 4　业务流与恢复

```mermaid
flowchart TD
 A[放行与清单冻结] --> B[访问和资格筛选]
 B --> C[重验资源并发起运输]
 C --> D[交接与实物占位]
 D --> E{独立 ID 和槽图一致}
 E -->|否| H[Hold 保留租约和证据]
 E -->|是| F[授权及 PJ CJ]
 F --> G[启动与逐片进度]
 G -->|确认缺失| Q[查询同一作业和位置]
 Q -->|无法确认| H
 Q -->|已执行| I[核对逐片结果]
 G -->|完成| I
 I -->|不一致| H
 I -->|一致| J[撤权与出站交付]
 J --> K[结算一次]
 K -->|下一工序| B
 K -->|末站| L[完成]
 H --> U[有审计的批准处置]
 U --> Q
```

**接口最低约束。** Command 带 runId、commandId、expectedVersion、due、source、correlationId。事实由 runId、commitSequence、factIndex 唯一定位。观测同时保留设备产生时间、接纳时间、来源版本、质量和原事务 ID。Frame 必须说明是物理真值、Host 观测还是插值。断点恢复先核 manifest 和持久化位置，再回放尾部并重建派生索引。未知执行结果先查后决策，禁止直接重发不可重复操作。

其余图见 [现状](01_PROJECT_AS_IS.md)、[协议](04_SEMI_PROTOCOL_AUDIT.md)、[渲染](07_UI_UX_AUDIT.md)。
