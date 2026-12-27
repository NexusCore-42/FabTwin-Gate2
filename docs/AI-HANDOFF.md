# FabTwin 项目交接给下一位 AI

> **当前进度 · Gate 5B 开发验收完成，待用户验收。** 请先看 [工艺控制](gate5b/00_SUMMARY.md) 和 [候选证据](gate5b/acceptance.json)。源码清单含未提交和未跟踪文件，保留工作树。以下均为历史交接。

> **当前进度 · Gate 4B 待独立复审。** Gate 4A 两轮复审通过。参见 [配方实验室与验收](gate4b/README.md) 和 [工作树身份及回放证据](gate4b/acceptance.json)。保留未提交工作树，等待两轮有界复核，不启动 Gate 5A。

## 历史交接记录

> **当前进度 · Gate 4A 候选待独立审查。** 用户已授权优先做生产调度，3D.3 暂缓。先看 [Gate 4A 摘要](gate4a/00_SUMMARY.md)、[用户指南](gate4a/02_USER_GUIDE.md) 与 [验收](gate4a/03_ACCEPTANCE.md)。入口为 Live Studio 的 lab、mix。核心在 Cim/Rtd/Scheduling、Mes/QueueTimers、Cli/QueueProjection、EquipmentJobs 与 frontend/src/live/Scheduling。下一步独立复核工作树和原始证据，先关注批次保管、CQT 截止边界、同输入比较。未授权启动下一阶段，以下为历史记录。

> **最新 · Gate 3D.2-R RC01** 工作树验收通过，保留 P2 RC02-013。后端 448/448，前端 28/28，五个独立反例全部关闭。先读 [摘要](gate3d2-r/00_EXECUTIVE_SUMMARY.md)、[复验指南](gate3d2-r/16_INDEPENDENT_VERIFICATION.md) 和 [并发拆分建议](gate3d2-r/15_NEXT_GATE_READINESS.md)。当前为单活动串行模型，尚未启动 3D.3。下方是历史记录。

> **更新 · Gate 3D.2** 已在 9ed4ad3 基线上实现双臂串行真空集群。先阅读 [最新验收记录](gate3d2/ACCEPTANCE.md) 和 [物理约束](gate3d2/CONSTRAINTS.md)。当前后端 374 项、前端 28 项通过，等待独立复核。下文为此前 RC02 交接基线，原 TODO 第 2 项的首版已实现，不要重复启动。RC02-013 仍开放。

> 从这里开始。当前代码基准为 `42b50853794f6a63ea2072fc40f8bc3dc098a466`，分支 `feat/fab-twin-engineering-studio-ui`。这是本交接文档之前的本地实现提交。先核对本地 Git，远端未必包含这些修改。
>
> **Gate 3D-R.1 RC02 为 PARTIAL PASS，Gate 3D.2 为 CONDITIONAL GO。** 制造与回放的关键证据通过。大日志历史性能有波动。尚未开始 Gate 3D.2，等待项目负责人确认范围。

## 一、目标与当前产品

FabTwin 面向 300 mm 半导体晶圆厂。长期目标是用同一套可确定性重演的制造模型验证设备动作、物料保管、物流、生产调度和异常处置。工程师应能从 3D 场景和事件历史追到每次真实提交，说明一片晶圆由谁保管、为什么能移动、故障时如何停、凭什么恢复、是否已经结算。模拟动作只能来自仿真状态。当前为本地工程仿真，不能作为实厂安全控制系统。

## 二、已经具备的能力

|阶段|实现与关键入口|
|---|---|
|Gate 1|Contracts、Configuration、Simulation。YAML、微秒虚拟时钟、原子事实、同刻派工屏障和 JSONL。Persistence 承担持久化和回放。|
|Gate 2|Material 独立物料账本，Equipment 设备与端口，AMHS 搬运，EAP 设备观察与作业交互。E84、E87、E90、E40、E94 为行为模型，协议合规仍需核验。|
|Gate 3A|多 OHT、轨段与控制区、预约、容量、交通仲裁、物流故障和 MCS 订单。MCS 管业务，AMHS 管执行。|
|Gate 3B / R / R.1|MES 批次及重入访问、FIFO RTD、工单对账、超时升级、Hold、人工授权和恢复。完整六批贯通制造与物流。|
|Gate 3C / Studio|本地 Server 会话、实时与历史观察、控制、检查点、恢复、浏览器 3D 和工程证据查看。|
|Gate 3D / R / R.1|单臂运动学、逐片搬运、Buffer、离散 Load Lock 与 Chamber 工艺、故障暂停与剩余时间、实例化确认、互锁与历史索引。详见 [操作指南](gate3d/INTERNAL_TRANSFER.md)。|

架构先读 [V1.1](architecture-v1.1.md)、[ADR](architecture-decisions.md) 和 [Gate 3B](gate3b-architecture.md)。后续里程碑以实际代码、[RC02 验收](gate3d-r1/rc02/00_EXECUTIVE_SUMMARY.md) 及用户的最新指令为准。

## 三、这次提交解决了什么

1. 独立审查的容量 1 却位于 Slot 2、两片共用一个槽两个反例均先失败，再转入永久回归。旧检查只识别腔室归属。现在检查配置、登记、范围、占用、工作集合、预约及责任。合法多容量不同槽仍可用。
2. 清故障、解除维护、Local → Remote 及加工边界核验物料。错误 Carrier、非法槽图、终止 CJ 和加工结果不明时禁止恢复。旧故障 ID 或版本不得清除新实例。
3. 区分正常等待、封闭物流环与部分生产。PS-17 的 A 批待处置时 B 批可完工，恢复检查点后仍需原作业证据。跨设备切换核对真实 Three.js Mesh 与 Material 的归属。
4. 扩展验收脚本，新增机器可读结果、缓存大小、失败退出码和候选身份核验。已保留原 RC01 报告。

### 从哪些源码开始

- [FaultPolicy.cs](../src/FabTwin.Equipment/FaultPolicy.cs) 的 ChamberEvidence、RejectUnsafeUnlock、RecoveryBlock。配合 [EquipmentModule.cs](../src/FabTwin.Equipment/EquipmentModule.cs)、[EquipmentResources.cs](../src/FabTwin.Equipment/EquipmentResources.cs)、[永久反例](../tests/FabTwin.Tests/Integration/ChamberRecoveryTests.cs) 阅读。
- [MaterialModule.cs](../src/FabTwin.Material/MaterialModule.cs) 是物料权威。[ProductionStateClassifier.cs](../src/FabTwin.Cli/ProductionStateClassifier.cs) 解释推进与等待。[LiveSession.cs](../src/FabTwin.Server/LiveSession.cs) 和 [HistoryIndex.cs](../src/FabTwin.Server/HistoryIndex.cs) 管历史投影。
- [ToolInterior.tsx](../frontend/src/live/ToolInterior.tsx)、[kinematics.ts](../frontend/src/live/kinematics.ts)、[FaultCenter.tsx](../frontend/src/live/FaultCenter.tsx) 及 [cross-tool.mjs](../frontend/scripts/cross-tool.mjs) 对应设备画面和验证。

## 四、如何启动和复验

Windows 工作区为 `D:\code\fab`。验收环境 PowerShell 7、.NET SDK 10.0.401、Node v24.22.3、Chromium。新工作副本先恢复锁文件依赖。有未提交改动先记录范围。不要覆盖用户工作树、删除已有会话或关停他人服务。

```powershell
git status -sb
git log -3 --oneline
dotnet restore FabTwin.sln
dotnet build FabTwin.sln -c Release -m:1
dotnet test FabTwin.sln -c Release --no-build -m:1
npm.cmd --prefix frontend ci
npm.cmd --prefix frontend test
npm.cmd --prefix frontend run build
pwsh -NoProfile -File scripts/Start-FabTwin.ps1 -Port 17460
```

端口空闲时打开 [Live Studio](http://127.0.0.1:17460/live)，选择 EFEM · Load lock · Etch，创建会话，选择 etch-a，打开 Tool interior。分别观察 42、85、140 µs，暂停检查晶圆、端口与设备。可在故障中心注入、确认、清除，保存检查点后恢复到新会话，定位历史并返回实时。历史禁止写入。普通完成态需要归档才能依赖重启后可见性。

完整验收另开独立副本和端口。六批和历史索引需要较长时间，等到进程结束，查看退出码与每项结果。

```powershell
pwsh -NoProfile -File scripts/Verify-Gate3dR.ps1 -Port 17461 -OutputDirectory artifacts/gate3d-r1/independent -IncludeBrowser -IncludeHistory -IncludeSix -IncludePerformance -IncludeLongRun
```

## 五、可信基线与未关闭事项

[机器摘要](gate3d-r1/rc02/acceptance-summary.json) 随仓库保存。原始证据在验收机 `artifacts/gate3d-r1/rc02/`，未随 Git 提交。另一台机器需按 [复验说明](gate3d-r1/rc02/11_INDEPENDENT_ACCEPTANCE.md) 重新生成。清单中的 baselineHead 是开发前基线，实际候选以源码摘要和构建 ID 区分。

- 后端 363/363，前端 28/28，均无跳过。构建包含 TypeScript 检查，独立 lint 未配置。16 项原不变量正例与变异检查通过。
- 完整场景使用 gate3b_reentrant_fab.yaml。6 批、150 片、9 台设备、3 台 OHT、2 条重入路线，完成 72 次访问、144 次运输、1,800 次加工，WIP 0。foup-6 的合法终点是 Buffer。30,874 次提交，独立回放 StateHash 和领域指标一致。见 [六批报告](gate3d-r1/rc02/08_SIX_LOT_ACCEPTANCE.md)。
- **RC02-013，P2**。四轮各 44 点全部等价且历史只读，两轮热查询超限。P95 分别为 4.120、4.261、2.971、2.901 秒，目标 3 秒。冷建约 571 秒。见 [性能证据](gate3d-r1/rc02/06_HISTORY_REGRESSION.md)。不能只引用最后一轮。未发现 P0 或阻塞性 P1。

## 六、TODO 与建议顺序

1. **Server / Persistence** 先在相同构建、日志和采样顺序下做可重复测量。区分冷建、完整前缀校验、锚点读取、局部回放与投影。检查长跨度的 #30076、#28029、#25592。保留全部 proof 与状态隔离验证。热 P50 ≤ 1 秒、P95 ≤ 3 秒、最大 ≤ 5 秒、#15000 ≤ 3 秒。保存失败和复测数据后再评估 RC02-013。
2. **负责人确认后启动 Gate 3D.2**。按 [准入决定](gate3d-r1/rc02/12_GATE3D2_ADMISSION.md) 先写状态表和失败反例，明确 EFEM、大气机械手、Aligner、Load Lock 双门与压力、真空传输模块和真空机械手的边界。先定义双门互斥、压差和许可，再实现跨模块预约、移交、中断与恢复。同步扩展 3D 和断点、历史、回放测试。
3. **后续技术债**。显式 Unknown 结果语义、增量索引与空间配额、多臂冲突、长文本覆盖、实机尺寸和协议核验见 [清单](gate3d-r1/rc02/13_REMAINING_TECHNICAL_DEBT.md)。本次不主动进入 Gate 4A，也不连接实机。

## 七、不可破坏的约束

保留单写者、SimTime + Delta + Phase + Sequence、非重入 CommittedEventBus、IDispatchPlanner 及原子 Fact 批次。Material 是唯一位置、预约和保管权威。Host 仅依据可见证据决策，设备按真实状态执行互锁。不得用视图反写制造状态，不得以错误预约、旧定时器、未确认结果或单纯 Running 推断完工。恢复失败不得清除责任、重置剩余时间或重复加工。回放仅应用已提交事实。任何守恒、历史等价或非法恢复反例失败都应停止扩大开发范围，先定位并修复。
