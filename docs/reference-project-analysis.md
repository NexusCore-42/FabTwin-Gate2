# FabTwin 开源参考项目研究

审查日期为 2026-12-07。本文汇总前三轮源码研究，并给出 V1.0 的采用结论。[正式架构](architecture-v1.md) · [架构决策](architecture-decisions.md)

证据来自公开仓库的固定提交、源码、目录、测试源码和可读数据。测试用例说明仓库准备验证的行为。本次没有运行第三方测试、仿真或性能基准。SEMI 修订取自公开目录，具体机台符合性需按适用标准正文、设备接口文件和独立报文样本验证。

工作区和可访问的 Pages 中没有找到独立的 FabTwin 原始架构文档，Google Drive 连接器当前未连接。V1.0 以聊天提供的项目约束和前三轮设计报告为可核实基线。发现原稿时可按架构决策编号逐条比对。

## 第一轮　工厂、物料运输与派工

| 仓库和证据 | 实际能力与边界 | FabTwin 采用结论 |
| --- | --- | --- |
| Synthetic Fab Simulator，MIT 代码，固定提交 63c3d3b。公开默认分支只有两次提交，最近提交于 2026-10-20。 | SMT2020 制造模型接入 SMAT2022 布局。实数 Product_3 和 Product_4 分别有 583 步和 343 步，WE_FE_108 分别重入 52 次和 26 次。源码有 Lot、换配方、组批、机内货位、有限 Stocker 和 Buffer、OHT 路段占用，以及设备／轨道／端口故障计时。Wafer 主要以数量参与处理，级联槽位缺少独立 Chamber 资格和故障身份。 | 采用工序定义与访问实例分离、资源预留、实到后开批、故障后剩余时间续跑等设计。FabTwin 增加逐片身份和位置守恒、独立 Chamber、跨模块原子交接。派生布局、数据与检查点不在 MIT 授权范围内。[固定源码](https://github.com/aletheia-ops/synthetic-fab-simulator/tree/63c3d3b27c2816ebe4bc9168c92d699db15fa93b) · [组批与容量测试](https://github.com/aletheia-ops/synthetic-fab-simulator/blob/63c3d3b27c2816ebe4bc9168c92d699db15fa93b/tests/test_dataset1_full_routes.py#L59) · [保管权源码](https://github.com/aletheia-ops/synthetic-fab-simulator/blob/63c3d3b27c2816ebe4bc9168c92d699db15fa93b/src/fab_sim/custody.py) · [数据声明](https://github.com/aletheia-ops/synthetic-fab-simulator/blob/63c3d3b27c2816ebe4bc9168c92d699db15fa93b/DATA_NOTICE.md) |
| AMHS Simulation 名称核对，最接近的同名库为 xiaosanmeng/amhs_simulation，固定提交 9ebe328，最近提交于 2024-06-18。补充比较 david-amirault/amhs，固定提交 12b7c76，最近提交于 2020-05-19。 | 同名库生成 OHT 遥测字段并尝试写入 Redis，车辆驱动文件只有待办。补充库的 SimPy Notebook 实际拥有有向轨道、站点和轨段容量、FOUP 取放、最短路、首台可用与最近车辆策略。站点是抽象资源。两个完整目录树均未找到项目许可证。 | 遥测字段可作为阅读参考。以补充库的交通场景启发 V1.0 轨道及派车测试。代码、Notebook 和数据均不纳入依赖或复制范围。[同名仓库](https://github.com/xiaosanmeng/amhs_simulation/tree/9ebe32853617c0c9ae2f65ec0c1737c42ace0ce3) · [补充仓库](https://github.com/david-amirault/amhs/tree/12b7c7645e74a8ca76d3053754c6da478bc7925f) · [交通仿真源码](https://raw.githubusercontent.com/david-amirault/amhs/12b7c7645e74a8ca76d3053754c6da478bc7925f/AMHS_realistic_sim.ipynb) |
| Fab Optimization，主仓 Apache-2.0，内置 PySCFabSim 为 MIT，固定提交 72f79b9，最近提交于 2026-11-03。 | 默认 LVHM 的 route_1 实数 521 步，WE_FE_108 出现 49 次。代码加载初始 WIP，提供 FIFO、CR、时间窗口规则和可替换求解策略。基线采用抽样搬运延迟和无容量排队，C++ AMHS 适配器只发命令，事务超时仍有占位。其 CQT 可触发返工或报废，Synthetic 的 CQT 记录超时后继续。 | 采用可替换派工、明确 CQT 策略、同输入 A/B。先建立 FIFO 与 CR 基线，避免将无容量运输的结果套到有限容量 FabTwin。现阶段无需 C++ 或 OR-Tools 运行依赖。SMT2020 数据再分发未获明确授权。[固定源码](https://github.com/altonalexander/fab-optimization/tree/72f79b95cdb27bbeb46aa3edbdc25d20eb3bee37) · [派工入口](https://github.com/altonalexander/fab-optimization/blob/72f79b95cdb27bbeb46aa3edbdc25d20eb3bee37/bench/tools/sim_runner.py#L143) · [模型边界](https://github.com/altonalexander/fab-optimization/blob/72f79b95cdb27bbeb46aa3edbdc25d20eb3bee37/docs/adr/0008-what-pyscfabsim-simplifies.md) · [数据授权说明](https://github.com/altonalexander/fab-optimization/blob/72f79b95cdb27bbeb46aa3edbdc25d20eb3bee37/data/smt2020/PROVENANCE.md) |

**验收转化。** 受限容量必须进入业务决策。Synthetic 的测试包含入口八个位置被两种产品各占四个、每种首道加工却至少需要五个 Lot 的情况。FabTwin 应能诊断缺料组批与入口满仓的循环等待，并保持物料账本一致。派工实验固定初始状态、外生投片与故障样本，统一运输、报废和 CQT 口径。[入口与组批测试](https://github.com/aletheia-ops/synthetic-fab-simulator/blob/63c3d3b27c2816ebe4bc9168c92d699db15fa93b/tests/test_dataset1_full_routes.py#L59)

## 第二轮　离散事件内核

| 仓库和证据 | 实际能力与边界 | FabTwin 采用结论 |
| --- | --- | --- |
| gcl-team/SNA，MIT，固定提交 44ea155。 | 单线程整数 ClockTime，一个按 Time 和 Sequence 排序的 PriorityQueue。测试覆盖乱序入队与同刻顺序。部分组件同步通知，事件 ID 用进程级计数，绝对停止策略先看当前时间再出队，可能跨过终点或遗漏终点同刻事件。时间转换会截断不足一个单位的持续时长。 | 采用单写者、整数时钟、堆、运行内顺序号和内核遥测基准思路。以只读时钟、不可变命令、窥视队首及阶段屏障补足确定性边界。[内核](https://github.com/gcl-team/SNA/blob/44ea155050500a9bd707d3d8d254ab6f8748d262/SimNextgenApp/Core/SimulationEngine.cs#L194) · [顺序测试](https://github.com/gcl-team/SNA/blob/44ea155050500a9bd707d3d8d254ab6f8748d262/SimNextgenApp.Tests/Core/SimulationEngineTests.cs#L62) · [停止策略](https://github.com/gcl-team/SNA/blob/44ea155050500a9bd707d3d8d254ab6f8748d262/SimNextgenApp/Core/Strategies/AbsoluteTimeRunStrategy.cs#L54) |
| li-haobin/O2DESNet，MIT，固定提交 9e0f5d8。 | 模块共享根 DateTime 时钟。每个 Sandbox 有 SortedSet，根递归查找下一事件，以时间和静态 Index 排序。事件包裹 Action，组件可同步串联调用。时钟测试存在，未找到跨模块事务、可序列化因果信封或可恢复回放。 | 采用共享时钟、分段运行及按状态变化累计利用率的思路。FabTwin 使用全局 FEL、类型化命令、唯一状态归属和提交后通知，避免逐事件遍历设备树与同步重入。[根时钟与 FEL](https://github.com/li-haobin/O2DESNet/blob/9e0f5d816f927598a2d88f1cb5fe8c77ac0173a0/O2DESNet/Sandbox.cs#L53) · [同步调用链](https://github.com/li-haobin/O2DESNet/blob/9e0f5d816f927598a2d88f1cb5fe8c77ac0173a0/O2DESNet/Demos/MMnQueue_Modular.cs#L60) · [占用时间统计](https://github.com/li-haobin/O2DESNet/blob/9e0f5d816f927598a2d88f1cb5fe8c77ac0173a0/O2DESNet/HourCounter.cs#L191) |

**验收转化。** 事件全序、领域事务、观测和可恢复日志分别测试。连续运行、独立进程运行和快照续跑应得到相同规范化提交、随机流和排序后的 FEL，KPI 用于解释差异。

## 第三轮　SECS／GEM、EAP 与设备端

| 仓库和证据 | 实际能力与边界 | FabTwin 采用结论 |
| --- | --- | --- |
| mkjeff/secs4net，MIT，固定提交 6f540a7。 | 实现 SECS-II Item、HSMS-SS 会话、System Bytes 关联、T3 和一次回复封装。正式测试覆盖分段解码、T3、不同 Device ID 与并发请求。在所读提交中 T8 启停调用被注释。未找到 E87/E90/E40/E94 领域状态机。 | 只引入通信适配器中的包。对选用发行包单独验证超时、重连、迟到响应与池化消息生命周期。Host 业务与设备状态由 FabTwin 实现。[固定源码](https://github.com/mkjeff/secs4net/tree/6f540a7540fc7a531d1d526c04375f4b05a7641f) · [通信测试](https://github.com/mkjeff/secs4net/blob/6f540a7540fc7a531d1d526c04375f4b05a7641f/test/Secs4Net.UnitTests/SecsGem.UnitTests.cs) · [T8 调用点](https://github.com/mkjeff/secs4net/blob/6f540a7540fc7a531d1d526c04375f4b05a7641f/src/Secs4Net/PipeDecoder.cs#L229) |
| a52715/SECS，MIT，固定提交 e0b2fa9。 | Host 与设备模拟分开，按消息处理器分发。E87 将 S14F1 当创建载具，E90 将 S12F1 当基片状态查询，E40 的线上处理器是配方报文，E94 将 S16F1 当创建 CJ。测试用相同映射断言管理器状态或 ACK。设备端多为固定应答，CJ 完成按数量计数，缺少按 PJID 幂等关联。 | 采用每机隔离会话、消息处理器、独立对端测试结构。协议表、状态机和测试向量均由目标标准版本及设备接口定义独立核验。[固定源码](https://github.com/a52715/SECS/tree/e0b2fa93e82f3daf31093df049617f86250bc4af) · [高级处理器测试](https://github.com/a52715/SECS/blob/e0b2fa93e82f3daf31093df049617f86250bc4af/src/SECS.Host.Tests/SemiHandlersTests.cs) · [公开 SECS-II 报文对照](https://www.hume.com/secs/msgs.html) |
| MC-xiaohe/SecsGem.Net，MIT，固定提交 bcc0b6a。 | 有简化 LoadPort、逐槽状态和 LOAD/UNLOAD/PROCESS 演示。逐片 ID、位置对象、E40/E94 管理器和自动化测试缺失。加工靠墙钟等待。T3 重发创建新等待对象，次数无法可靠延续。 | 参考装卸演示的观测点。FabTwin 用仿真时钟和逐片状态实现流程，主动命令超时后先对账，再决定是否重试。[固定源码](https://github.com/MC-xiaohe/SecsGem.Net/tree/bcc0b6a5e264f735188cb95231934ff58b3e32d8) · [端口流程](https://github.com/MC-xiaohe/SecsGem.Net/blob/bcc0b6a5e264f735188cb95231934ff58b3e32d8/src/SecsGem.Net/Gem/GemConnection.cs#L451) · [T3 重发](https://github.com/MC-xiaohe/SecsGem.Net/blob/bcc0b6a5e264f735188cb95231934ff58b3e32d8/src/SecsGem.Net/Hsms/HsmsTcpConnection.cs#L174) |

**架构补足。** 三轮研究没有找到足以作为 E84、RMS、FDC 或 R2R 端到端基线的实现。E84 按物理交接边界建模，RMS 管版本与授权，FDC 输入过程数据并给出处置建议，R2R 只调整后续运行的候选参数。标准版本及 V1.0 覆盖范围见[正式架构的标准映射](architecture-v1.md#8-标准映射)。[SEMI E84](https://store-us.semi.org/products/e08400-semi-e84-specification-for-enhanced-carrier-handoff-parallel-i-o-interface) · [SEMI E170](https://store-us.semi.org/products/e17000-semi-e170-specification-for-secured-foundation-of-recipe-management-system-sforms) · [SEMI E133](https://store-us.semi.org/products/e13300-semi-e133-specification-for-automated-process-control-systems-interface)
