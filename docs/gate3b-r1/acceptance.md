# Gate 3B-R.1 验收矩阵

## 结果

所有路径相对于 `artifacts/gate3b-r1/`。验收依据是已提交事实、实际处理次数与独立回放。保留早期失败记录以便定位，不将它们计入最终通过数。

| 项目 | 实测 | 证据 |
|---|---|---|
| 后端最终 Debug | 274 通过，0 失败，0 跳过，5 分 10 秒 | final.trx |
| 后端阶段性 Release | 273 通过，0 失败，0 跳过，4 分 52 秒 | release.trx |
| 前端 | 17 通过，0 失败，0 跳过，Vite 构建通过 | node.log、build.log |
| 人工等待 | 86 个事实批次，2 次实际加工，0 次结算 | hold/raw、hold/replay |
| 批准核实 | 120 个事实批次，2 次实际加工，1 次结算 | authorized/raw、authorized/replay |
| 正常六批 | 27,174 个事实批次，30,874 次提交，2 次运行、回放和 33 µs 续跑一致 | normal/comparison.json、normal/integrated.json、normal/resume/result.json |
| 通信异常六批 | 27,176 个事实批次，72 个唯一启动请求，72 次结算，六份业务报告回放一致 | concurrent-check.json、concurrent-replay |

两组六批均完成 6 Lot、150 Wafer、72 Visit、144 Order、1,800 次实际加工。正常运行 JSONL 共 359,113,697 字节，SHA-256 为 `58de8a377ce3ee0cd099f0f92fbfaa5513d73dd1c2e67c144ef52fd48cf43e50`，与保留的上轮基线相同。正常运行两次墙钟耗时中位值约 25.55 分钟，存在并行实验负载。异常运行 SHA-256 为 `c39cc55d6630532df4b2d97cc55809160ccb8657f5cab973da240edd5b3dd0d5`。

## 场景对应关系

| 编号 | 验证内容 | 依据 |
|---|---|---|
| R1-01 至 03 | 1、10、50 µs 分别覆盖启动未确认、Running 继续监护及终态查询 | HostBoundaryTests.LostCompletionRequiresTerminalReadback，before.trx 中前两项原先失败 |
| R1-04 | 报告丢失时只凭有效查询和物料核验继续 | CompletionRequiresReceivedReportOrSuccessfulReadback |
| R1-05、07、08 | 首次查询无响应，使用新编号重查，迟到和重复报告只结算一次 | LostFirstQueryUsesFreshIdAndLateReportCannotSettleTwice |
| R1-06 | 查询预算耗尽，Lot 和 Visit 同时挂起。授权查询再次超时，回到版本 3 待处置 | ExhaustedQueriesLeaveAnOwnedHold、AuthorizedQueryTimeoutRequiresFreshDisposition |
| R1-09、10、14 | 120 和 131 µs 拒绝过期、重复批准，130 µs 批准只查一次。七处断点续跑逐字节一致 | ApprovalProbesOnceAndPreservesEveryCheckpoint |
| R1-11、12 | 设备先于 Host 进入运行，实际停机拒绝旧观测下的资源申请 | HostIsolationTests |
| R1-13 | 排空后无推进条件的 Processing 同时报出 R16、R18、R22 | DrainedProcessingWithoutEvidenceIsAStall，诊断函数级测试 |
| R1-15 | 注入计数、故障暂停、资源和待恢复动作 | [专项记录](fault-snapshot.md) |
| R1-16 至 18 | 超时、生产挂起、按真实提交定位晶圆 | [前端证据](workbench.md) |
| R1-19 | 正常六批重复、只读回放及续跑 | Invoke-ProductionExperiment.ps1 与 Verify-Gate3bIntegrated.ps1 |
| R1-20 | lot-a001 完工报告丢失、lot-a002 启动响应丢失，核对目的与唯一请求 | Verify-Gate3br1Recovery.ps1 |

## 构建与复核边界

长场景使用独立发布目录内的冻结 Release，CLI SHA-256 见 normal/comparison.json。冻结后收紧了恢复事实校验、排空诊断及只接收报告模式的默认期限。正常场景无 faults，异常六批显式配置 500 µs，均未走变更的默认期限或人工处置路径。异常六批用最终 Debug 独立回放并比对六份业务报告。最终 Debug 新增授权后超时测试。完整正常六批四阶段没有在最终 Debug 二次全部重跑。

最早一次沙箱测试因 VSTest 连接超时中止。早期 Debug 发现连续运行少推进至终点的尾记录，修复测试驱动后保留逐字节比较。隔离构建的测试夹具因假定标准 CLI 输出目录未能启动，最终回归均使用标准目录。前端 FabViewport 构建体积约 572 kB，Vite 提示分块警告。

还需独立复核的边界包括可信场景操作者与在线身份的区别、非终态未来事件有效性、复合设备与通信异常并发、创建请求无法核实后的工程复核。归档只读。尚未启动 Gate 4A。
