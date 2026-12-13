# Gate 3B-R.1 异常恢复与可信度验收

工作区基于 b311f05，包含此前未提交的 Gate 3B-R 与 Studio 修改。本轮仅涉及 R.1，SEMI 状态映射仍待 Gate 5A 核验。

## 通信与生产边界

`JobReconciliation.cs` 将建立 PJ、建立 CJ、启动和完工分为四类目的。创建和启动请求超时只查询原作业，无法确认时直接升级，禁止再次启动。完工监护由发送 Start 时的虚拟时钟启动，允许在启动响应前到期。查询编号为 `check/{原请求号}/{次数}`。Running 只可确认启动。监护查询完成要求 CJ、PJ、成员集合和唯一加工记录一致，MES 再验证配方、原作业来源、槽图及最终运输。成功响应与已收到的终态报告竞合时，不会再次结算。

`eap.definition.faults.completionDeadline.microseconds` 是首次查询相对 Start 的延迟。`monitoring` 下的 interval、maximumAttempts、total 分别限制查询间隔、总次数及从首次查询起的时间预算，默认 10 µs、8 次、150 µs。超时受剩余预算约束。仅配置 faults 但未明确完工查询策略时，保留只接收报告的语义，150 µs 后仍无完成证据将升级。长工序应显式配置适当预算。无 faults 的旧场景沿用正常报告链路。

`MesRecovery.cs` 采用精简状态机。生产挂起与案例开启处于同一事实批次。批准必须携带当前案例版本、操作者与原因。可信场景仅能请求一次原 CJ 只读查询，授权事实与查询调度原子提交。未得到确认时继续挂起，需要新版本的批准。PJ/CJ 创建不确定或已有独立 Hold 时只允许工程复核。未实现自动救援、人工强制完工或在线权限系统。

```mermaid
stateDiagram-v2
    [*] --> AwaitingDisposition: Lot 和 Visit 挂起
    AwaitingDisposition --> Verifying: 按版本批准原作业查询
    Verifying --> AwaitingDisposition: 超时或证据不足
    Verifying --> Closed: 原作业完工且物料核验通过
    Closed --> [*]: 回到 Processing 核验屏障
```

案例 ID、版本、决定、查询号和证据版本随事实进入快照。历史由按提交顺序排列的 RecoveryCaseOpened、RecoveryCaseChanged 和 RecoveryCaseClosed 构成。关闭后走原有撤销访问、出库和结算路径。独立审计核对接收事务、加工记录及实际物料。单独出现设备 Completed 无法放行。

## 读取隔离和终止诊断

`HostReadView.cs` 在 MES 规划与命令处理入口限制可读状态。Host 可读 EAP 观测、MES、MCS 和授权物料数据。设备与车队资源侧通过有限接口返回拒绝原因。AuditReadView 保留完整检查点。此隔离属于进程内能力边界。整机报警解除通知若丢失，仍需新观测更新 Host。

`Gate3bAudit.cs` 在提交期间检查对账证据，报告时检查恢复责任、活动 CJ 与有执行戳的载具预约。队列耗尽时对生产任务检查 INV-R16、R18、R22。已识别的设备恢复或物流闭环优先走专门诊断。未解释的停滞返回 stalled，invariantsPassed 为 false，terminalIssues 列出原因。人工等待返回 awaitingDisposition。保留旧状态 blocked，classification 给出 resourceBlocked。守恒通过不能证明生产完成。终点活性检查不证明任意未来事件必然能推进，也不检测所有可能的活锁。

## 复现

从仓库根目录运行，使用空输出目录，保留之前的验收证据。

```powershell
dotnet test FabTwin.sln -c Release -m:1
dotnet publish src/FabTwin.Cli -c Release -m:1 -o artifacts/recheck/bin
$cli = "artifacts/recheck/bin/FabTwin.Cli.dll"
foreach ($name in @("hold","authorized","concurrent")) {
    $out = "artifacts/recheck/$name"
    New-Item -ItemType Directory -Path $out
    dotnet $cli gate3b-run "scenarios/acceptance/gate3br1_$name.yaml" "$out/events.jsonl" --report-dir "$out/raw"
    dotnet $cli gate3b-replay "$out/events.jsonl" --report-dir "$out/replay"
}
./scripts/Invoke-ProductionExperiment.ps1 -Cli $cli -Scenario scenarios/acceptance/gate3b_reentrant_fab.yaml -OutputDirectory artifacts/recheck/normal -Replications 2 -PauseAt 33 -VerifyIntegrated
```

hold 的退出码应为 4，authorized 应为 0。参阅 [断点实验](fault-snapshot.md)、[工作台](workbench.md) 与 [验收矩阵](acceptance.md)。
