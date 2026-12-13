# Gate 3C 运行记录

基线为 feat/fab-twin-engineering-studio-ui 的 b311f05 和未提交的 R、R.1、Studio 成果。保留历史成果，不推送。

- 3C.0 已复核 docs/audit、gate3b-r 和 gate3b-r1。撤权失联、部分中止和空故障配置已做专项回归。RecoveryClosureTests.cs 及 [04](04_RECOVERY_CLOSURE.md) 记录边界。
- 3C.1 复用 ProductionSessions、SimulationEngine、SimulationReplay，新增 RunBoundary 区分派工提交与事件执行。既有 CLI 继续拒绝未知外部输入。交互恢复另行校验实时输入前缀和快照。
- 3C.2 新增 FabTwin.Server/Program.cs、LiveSession.cs，引用 CLI 组合根。浏览器同源，REST 控制，SSE 发送版本通知。[协议](20_SERVER_ARCHITECTURE.md) 和 [运行时](10_SIMULATION_RUNTIME.md) 说明时钟、版本、检查点及恢复。
- 3C.3 frontend/src/live/useSession.ts、project.ts 接收增量与实时帧，维护独立历史光标。实测离线从提交 37 恢复至 38。
- 3C.4 LiveOperations.cs、Operations.tsx 支持入厂、投片与 MES 操作。3C.5 同一入口接入设备和运输。3C.6 LiveFaultRules.cs、LiveLinkFaults.cs 提供可追溯故障。验收见 [30](30_PRODUCTION_OPERATIONS.md)。
- 3C.7 LiveStudio.tsx、live.css 接入实时和展示视图。浏览器复验见 [62](62_BROWSER_VERIFICATION.md)。
- 3C.8 九个预设入口见 [50](50_SCENARIO_CATALOG.md)，运行 ./scripts/Start-FabTwin.ps1 后访问 http://127.0.0.1:7319/live，详见 [51](51_DEMONSTRATION_GUIDE.md)。
- 3C.9 已修复统计窗口、初始和派工提交观测、事件间精确停时。后端 305、前端 22 项通过。脚本 LiveChecks、Compare-LiveEvidence、Measure-Live、Check-Saved、Compare-Six 分别提供会话、确定性、响应、重启与回放证据。见 [60](60_TEST_REPORT.md) 和 [61](61_PERFORMANCE_REPORT.md)。

当前 PARTIAL PASS。独立评审、缺失负例、重载性能与多重故障留待复核，见 [63–65](63_INDEPENDENT_ACCEPTANCE.md)。不进入 Gate 3D。后续恢复上下文时先核对服务健康和报告引用的证据目录，不覆盖既有运行。
