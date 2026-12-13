# 01　实际系统与证据边界

2026-12-12，Windows 本地工作树。git branch -avv 显示 feat/fab-twin-engineering-studio-ui 与本地 origin 同指 b311f05，main 与 origin/main 在 fcd0093，feat/gate3b-mes-rtd 在 bdeb067。未 fetch。当前链 13 次提交，fe6f880 设备，fcd0093 物流，08a9359 修正死锁释放证据，26f7dc6 至 c2aa96a 引入 MES、访问、FIFO、运输、加工、场景和审计，bdeb067 记录证据，9bba607 与 b311f05 加入 Studio。历史证明变更来源，验收以 [08](08_TEST_AND_VALIDATION.md) 为准。

初始 git status 有 11 个已改文件，集中在 frontend/{public/studio/gate3b-integrated.json,scripts/project-gate3b.mjs,src/{adapters/{contracts,loadStudioDataset}.ts,app/{App,WorkspaceViewport}.tsx,components/{Inspector,Timeline}.tsx,styles/workspace.css,visualization/{FabViewport.tsx,scene.ts}}}，另有未跟踪 src/app 下 replay.ts、useReplayClock.ts（相对 frontend）。审计包含两者。单独检出 HEAD 无法复现这套播放控件。未把根目录历史压缩包当运行输入。

## 可执行路径

根无 README。global.json 锁 SDK 10.0.401/latestPatch，Directory.Build.props 启用 net10.0、nullable。FabTwin.sln 下九个产品项目和一个测试项目。下文裸文件名按本表目录定位，测试以 tests/FabTwin.Tests 为根。没有发现运行中的 Web 服务契约、容器部署或仓内 CI 定义。

|层与路径|实际接口及所有权|证据等级|
|---|---|---|
|src/FabTwin.Contracts|Messages.cs、SimulationPorts.cs、Gate2、Logistics 定义命令、事实、读视图与端口，CanonicalJson.cs 规范化|已测，哈希与反例见 Kernel|
|src/FabTwin.Simulation 和 FabTwin.Persistence|SimulationEngine.Submit/RunNext/RunUntil，KernelState，SimulationReplay，JsonlJournal，JsonSnapshotStore|已测，生产域 CLI 续跑仅部分|
|src/FabTwin.Material|MaterialModule、CarrierTransitions 持有位置、移动版本、预留和保管关系|已测，见 MaterialLedgerTests|
|src/FabTwin.Equipment|EquipmentModule 的多个 partial 文件，EquipmentReducer，E84Endpoint，EquipmentJobs，EquipmentBehaviors|已测有限行为，跨工艺泛化未验证|
|src/FabTwin.Amhs|AmhsModule 与 Fleet/FleetModule 两代路径，FleetTraffic、FleetStorage、FleetRecovery|已测离散资源，连续几何未实现|
|src/FabTwin.Cim|Mes/MesModule、OperationVisit、MesDispatch、MesTransport、MesEquipment，Mcs/McsModule，Rtd/FifoDispatch|已测固定路线和 FIFO，生产策略部分|
|src/FabTwin.Eap|EapModule.Send、Deliver、Receive、Timeout、Report 与 EapModels|内部往返已测，GEM 互操作未实现|
|src/FabTwin.Cli|Program.cs、Configuration、Gate2ScenarioRunner.{Fleet,Production}.cs、Gate3bDispatchResources、Gate3aAudit、Gate3bAudit|运行装配、业务读模型和审计混合|
|frontend|package.json 的 React 19、Three 0.185、Vite 7，scripts/project-gate3b.mjs → public/studio → src/adapters/loadStudioDataset.ts → app/App.tsx|静态投影可运行，回放部分，旧 E2E 失败|

## 图 1　当前架构

```mermaid
flowchart LR
 Y[YAML] --> C[CLI loader / runner]
 C --> K[SimulationEngine]
 K --> D[Plan / draft]
 D --> M[MES / FIFO / MCS]
 D --> A[Fleet / E84]
 D --> E[EAP / Equipment]
 A --> L[Material]
 E --> L
 M --> H[CLI production host]
 H --> E
 H -.读取设备账本.-> E
 D --> J[Commit / JSONL]
 J --> R[Reducer / State]
 R --> K
 J --> Q[Replay / Audit / Summary]
 Q --> Z[归档 ZIP 和 JSON]
 Z --> P[Node 离线投影]
 P --> U[静态 Studio / Three]
```

配置需区分 configs/scenarios 的 Gate 2/3A、scenarios/acceptance 的 Gate 1/3B、tests 下 Fixtures 和 configs/{archetypes,tools_seed}.yaml。验收只归因于命令实际读取的场景。src/FabTwin.Cli/README.md 停在 Gate 2，Program.cs:22–25 才列出后两代命令。frontend 需单独安装锁定依赖、构建、预览，运行 CLI 不会刷新浏览器。scripts/Verify-Gate3bIntegrated.ps1 比对两次日志及摘要，是专项验收脚本。

仅规划的 4A/4B/5A/5B 见 docs/architecture-decisions.md:103。容易误读的能力包括界面的 Simulation 导航、1×、Wafer 定位和 host 观察，分别见 [07](07_UI_UX_AUDIT.md)、[04](04_SEMI_PROTOCOL_AUDIT.md)。未逐字验证所有历史文档、历史二进制、每个配置组合及每条分支。
