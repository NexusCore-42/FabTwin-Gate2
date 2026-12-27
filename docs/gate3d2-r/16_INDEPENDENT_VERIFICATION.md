# 独立复验（PowerShell 7）

使用完整 RC01 工作树，从 D:/code/fab 执行。需已安装 Node、npm、浏览器及前端依赖。SDK 可使用本机隔离副本或全局 10.0.401。启动脚本等待健康检查成功，若已有其他版本请改用独立端口并同步修改下文端口。

```powershell
Set-Location D:/code/fab
$local="$PWD/artifacts/gate3d2-r/sdk"
if(Test-Path "$local/dotnet.exe"){$env:Path="$local;$env:Path"}
pwsh -NoProfile -File scripts/Start-FabTwin.ps1 -Port 7319
Start-Process 'http://127.0.0.1:7319/live'
```

进入 Vacuum Cluster（cluster），点 etch-a 打开内部视图。逐次运行至下列绝对微秒时点。观察晶圆、末端、门、压力、预约和故障实例。

|µs|应观察到|
|---|---|
|84|大气，对准台|
|97|大气侧开门，robot-a|
|114|关门抽气，ll|
|131|真空侧开门，vtm-arm，目标 ch-a|
|158|关门，ch-a 加工|
|223|关门充气，ll|
|240|大气侧开门，robot-a|

以下命令创建两个独立的模拟会话并输出链接。可在注入后加 Read-Host 暂停人工查看。故障中心先核实当前持片、预约、门压及实例，再确认、重新读取版本、解除。这里的 confirmed 仅用于受控仿真。已在 17669 端口验证两条路径完成，详见 artifacts/gate3d2-r/demo-output.txt。

```powershell
$base='http://127.0.0.1:7319'
function Invoke-ClusterReviewAction($action,$payload) {
    $uri="$base/api/sessions/$($script:run.id)"
    $body=@{commandId=[guid]::NewGuid().ToString();runId=$script:run.id;expectedVersion=$script:run.revision;payload=$payload}|ConvertTo-Json -Depth 5
    $script:run=Invoke-RestMethod "$uri/$action" -Method Post -ContentType application/json -Body $body
    while($script:run.status -eq 'Running'){Start-Sleep -Milliseconds 100; $script:run=Invoke-RestMethod $uri}
    if(!$script:run.auditPassed){throw 'Audit failed'}
    $tool=$script:run.state.'equipment/etch-a'
    $ledger=$script:run.state.'material/ledger'
    [pscustomobject]@{Action=$action;Time=$script:run.virtualTime;Commit=$script:run.commitSequence;Status=$script:run.status;Environment=$tool.environment;Robots=$tool.robots;Wafer=$ledger.wafers[0];Reservations=$ledger.waferReservations;Fault=($tool.faultHistory|Select-Object -Last 1)}|ConvertTo-Json -Depth 12
}
foreach($type in 'equipment-fault','chamber-fault'){
    $script:run=Invoke-RestMethod "$base/api/sessions" -Method Post -ContentType application/json -Body '{"scenarioId":"cluster"}'
    "$base/live#$($script:run.id)"
    Invoke-ClusterReviewAction speed @{speed=100;accelerated=$true}
    foreach($t in 84,97,114,131){Invoke-ClusterReviewAction run-until @{until=$t}}
    $actor=@{operator='reviewer';equipmentId='etch-a';reason='Simulated custody inspection';confirmed=$true}
    if($type -eq 'chamber-fault'){$actor.chamberId='ch-a'}
    Invoke-ClusterReviewAction $type $actor
    foreach($action in 'ack-fault','clear-fault'){
        $f=$script:run.state.'equipment/etch-a'.faultHistory[-1]
        Invoke-ClusterReviewAction $action ($actor+@{faultId=$f.id;version=$f.version})
    }
    foreach($t in 158,223,240){Invoke-ClusterReviewAction run-until @{until=$t}}
    Invoke-ClusterReviewAction resume @{}
    if($script:run.status -ne 'Completed'){throw $script:run.status}
}
```

同步篡改两份物理证据、损坏暂停位和移除预约只能在隔离测试视图构造。以下 GateAudit 一次运行五个反例和五个对照。验收入口使用独立空闲端口。需要专项评估时额外传 -IncludePerformance，单轮不构成关闭 RC02-013 的证据。

```powershell
dotnet test FabTwin.sln -c Release --filter 'FullyQualifiedName~ChamberRecoveryTests.GateAudit'
pwsh -NoProfile -File scripts/Verify-Gate3d2R.ps1 -Port 17664 -IncludeBrowser -IncludeSix -IncludeHistory
if($LASTEXITCODE){throw 'Acceptance failed'}
$s=(Get-ChildItem artifacts/gate3d2-r/independent -Directory | Sort-Object CreationTime -Descending | Select-Object -First 1).FullName
```

直接查看本轮原件时执行下一行。查看刚重跑的结果则沿用上面的 $s。

```powershell
$s='artifacts/gate3d2-r/rc01/833d767a25d9457dac6ed6e2ae863c44'
```

```powershell
Get-Content "$s/summary.json","$s/matrix.json","$s/long/comparison.json"
(Get-Content "$s/candidate-manifest.json" -Raw|ConvertFrom-Json).sourceHash
$trx=[xml](Get-Content "$s/results.trx" -Raw)
$trx.TestRun.ResultSummary.Counters
$trx.TestRun.Results.UnitTestResult | Where-Object testName -Match 'GateAudit|ChamberAudit' | Format-Table testName,outcome
Get-Content "$s/cluster.log"
Get-Content docs/gate3d2-r/acceptance-summary.json
```
