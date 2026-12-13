# Gate 3B-R 独立复审 · 2026-12-12

审查对象为 feat/fab-twin-engineering-studio-ui 分支 b311f05 上的未提交工作区，包含新增代码、前端数据、文档和验收材料。此次仅新增本报告，不改原验收结果。判定基于当前文件和隔离副本实测。

**总评 PARTIAL PASS，Gate 4A 暂缓。** 首要阻塞为完工证据丢失后的未决状态，以及人工处置不能可靠传递至 MES。未发现本轮实验中重复加工、凭空移片或错误结算。现有安全性断言通过仍允许生产永远不能推进。原 69 分保留为开发方自评，本次没有对全部维度重新计分。

## 一、复审发现

### R-01 · P1　一次查询把“已启动”当作“完工失联已处置”

src/FabTwin.Eap/EapModule.cs:58–59 在发送启动命令时安排一次 Deadline。103–109 只在当时已 Accepted 或 TimedOut 时触发，Pending 分支没有重新安排。JobReconciliation.cs 的 QueryOriginal 对 check/ 请求去重，Matches 对 StartControlJob 同时接受 Running 和 Completed。ResolveQuery 随后写入 Reconciled。src/FabTwin.Cim/Mes/MesEquipment.cs:58–69 仍要求 Completed，收到 Running 就继续等。结果是设备最终完工，MES 在无后续事件时永久等待。

该判断用于启动回执对账有合理性。用于完工报告失联时还必须继续监视。建议分开 StartConfirmed 和 CompletionPending，按原 CJ 加查询代次做有界重查，越过预算则生成待处置案例。任何一次查询都不能重发启动命令。加入截止时间落在 Pending、Running、Completed 三个窗口的测试，覆盖相同虚拟时刻的先后顺序。禁止用缩短加工时间或固定加大 deadline 规避反例。

### R-02 · P1　人工处置没有传到生产访问

同一启动成功、完工报告丢失场景中，再丢失查询回执。101 µs EAP 已写入 ManualDisposition，CLI 仍报告 blocked，Visit 仍为 Processing，reason 为空，pendingCount=0。Gate3bDispatchResources.ReadReceipt 只对原事务超时且 queryId 为 reconcile/ 的路径转换恢复结果。Processing 阶段检查的是 ObservedJob，未消费 check/ 的人工处置结论。docs/gate3b-r/13_FAULT_RECOVERY.md 所示“待人工处置并挂起”不能泛化到此分支。

建议将终止对账结果关联到 Visit，发布带原因、受影响片集、原请求和查询 ID 的 Hold 或等效明确状态。保留现场与资源。验证重复批准、过期批准、迟到完工报告不会触发二次加工或二次结算。

### R-03 · P1　故障列表漏掉真实超时和挂起

frontend/src/components/EvidencePanel.tsx:46–49 用事实名正则加 Rejected 结果筛选。真实 HostRequestTimedOut 不包含 timeout，LotProductionHeld 不包含 hold。身份验证丢回执反例中，提交 56 的超时、提交 58 的挂起均为 Applied，实测套用相同谓词两项都返回 false。此为日志与筛选逻辑的组合验证，未将该临时故障日志另行打包进浏览器。

建议由投影生成稳定的事件分类和关联 ID，保留原始事实名。补录含异常的浏览器夹具，要求在 Faults & recovery 中可查到超时和挂起，点选跳到精确提交。正常归档通过浏览器测试无法替代此项。

### R-04 · P1　Host 隔离仍有限

Gate3bDispatchResources.ReadJob 已改看 EAP 投影，原设备作业账本旁路有实质改善。但 Rejection 仍通过 EquipmentModule.Read 和 BehaviorState.Key 同步取得设备内部可用性，MesEquipment.NextEquipment 仍检查物料真值。需要书面限定哪些属于仿真资源互锁，哪些属于 Host 可获信息。tests/FabTwin.Tests/Integration/HostBoundaryTests.ProductionPlanningDoesNotDependOnThePrivateDeviceLedger 仅扫描三个源码字符串，无法证明运行期权限。建议增加拒读设备私有键的视图测试，冻结 Host 观测后验证派工不能通过其他路径提前感知变化。

### R-05 · P2　恢复、验收与性能结论的边界

- ProductionCheckpointTests 在 minimal 场景按事实类型切点验证字节一致，具备实质价值。现有摘要不足以证明全部 16 类边界，尤其是对账中、故障注入规则计数器、独立 Host 重启。建议为每种断点保存命中谓词、切点提交、恢复后终态和差异。
- artifacts/gate3b-r/.gitignore 排除了 events.jsonl 与 raw/。本机原始文件齐全，但只复制 Git 可见文件时，验收脚本无法直接复核。建议给验收包提供校验清单和复建入口，明确区分历史公开归档与本机重新生成的运行。
- docs/gate3b-r/22_PERFORMANCE_ANALYSIS.md 所述约 40% 来自不同版本、不同负载和更少提交的端到端比较。原 39,854 次提交变为 30,874，不能据此认定同工作量优化 40%。应在同机、同配置、同持久化和观测粒度下交叉重复运行。

## 二、最小复现实验

使用独立副本，在仓库根执行。以 scenarios/acceptance/gate3b_single_lot.yaml 为唯一输入模板，每次只改 eap.definition。保留 delay=1、timeout=20、duplicateMessages=false。下表各组独立运行。所有组退出时均已无待处理命令，前四组均实际产生两次 ProcessingCompleted，不变量均通过。

|组|差异|实测结果|
|---|---|---|
|tim1|丢完工报告，deadline=1|未产生对账查询，blocked，Processing，退出 4|
|tim10|丢完工报告，deadline=10|41 µs 查询，43 µs Running 及 Reconciled，46、60 µs 各完成一片，blocked，Processing，退出 4|
|tim50|丢完工报告，deadline=50|81 µs 查询，83 µs Completed 及 Reconciled，最终 completed，退出 0|
|manual|同 tim50，加 dropQueryResponses=true|101 µs ManualDisposition，blocked，Processing，退出 4|
|idloss|仅丢身份验证回执|waitingForExternalInput，Held，故障列表谓词漏掉两条关键证据|

```powershell
dotnet build -c Release -m:1 -p:NuGetAudit=false
$cli = "src/FabTwin.Cli/bin/Release/net10.0/FabTwin.Cli.dll"
$base = Get-Content scenarios/acceptance/gate3b_single_lot.yaml -Raw
$out = New-Item -ItemType Directory -Path ("review-" + [guid]::NewGuid().ToString("N"))
foreach ($name in 'tim1','tim10','tim50','manual','idloss') {
    $link = @{delay=@{microseconds=1};timeout=@{microseconds=20};duplicateMessages=$false}
    if ($name -eq 'idloss') {
        $link.dropResponseFor = 'host/visit/5/lot-a/1/0/1/VerifyingIdentity'
    } else {
        $deadline = if ($name -eq 'manual') {50} else {[int]$name.Substring(3)}
        $link.faults = @{dropCompletionFor='cj/visit/5/lot-a/1/0/1';completionDeadline=@{microseconds=$deadline}}
        if ($name -eq 'manual') {$link.faults.dropQueryResponses=$true}
    }
    $json = ConvertTo-Json $link -Depth 6 -Compress
    $path = Join-Path $out.FullName $name
    ($base -replace '(?m)^  - definition: .*$', "  - definition: $json") | Set-Content "$path.yaml" -Encoding utf8
    dotnet $cli gate3b-run "$path.yaml" "$path.jsonl" > "$path.json"
    Get-Content "$path.json" -Raw | ConvertFrom-Json | Select-Object status,pendingCount,invariantsPassed,visits
}
```

## 三、已复核证据

- Release 串行构建通过，0 警告、0 错误。关闭了 NuGetAudit，未做依赖安全验证。dotnet test -c Release --no-build 实测 259/259，0 跳过，4 分 44 秒。

- Node 测试 13/13，tsc 和 Vite 构建通过。FabViewport 分块 571.51 kB，仍有体积警告。
- 对默认归档和 --acceptance 归档分别运行 frontend/scripts/browser-smoke.mjs。两套均覆盖 1440×900、1920×1080、2560×1440，每个组合 14 项检查，均无控制台错误。这是 6 组运行，包含重复检查。
- 本次读取原有 run-1、run-2、resume 三份日志，分别计算 SHA-256，均为 58de8a377ce3ee0cd099f0f92fbfaa5513d73dd1c2e67c144ef52fd48cf43e50。在副本中运行 scripts/verify-production-projection.mjs，以 FABTWIN_ACCEPTANCE_DIR 指向原始只读输入。30,874 次提交、52,000 条事实、7,488 次移动、156 个物料对象、72 次唯一结算，物料轨迹一致，四组领域报告摘要相符。本轮未重新生成完整六批双跑及续跑，以上是既有证据复核。未执行远程 CI 或标准符合性测试。

## 四、放行建议

保持 L2、部分 L3。先解决 R-01 至 R-03，再验证 R-04 的读权限和 R-05 的异常断点。对新增反例要求无重复加工、无重复出站、无空队列且无人负责的非终态。将对账用途、证据版本、下一步动作及最终处置展示在同一条验收链上。原始归档、审计和测试报告均保留。
