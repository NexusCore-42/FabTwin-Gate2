# Gate 4A 复验记录

## 第一轮审查后的候选

独立审查 FT-20261227-G4A-AUDIT-01 未发现阻塞项。只更新 Scheduling.tsx、language.tsx 和浏览器检查 scheduling.mjs。Compare 明示从预置输入开始，设备页解释候选可重复且含受阻请求，待派工时间截止到认领。未改动制造逻辑、投影或 KPI 公式。

基准 HEAD 为 9ed4ad3e6c45d7a6dba9604038e9186dca0efeb0。新候选 290 文件，SHA-256 为 `9a7147fef9ab67a0f842e44a48056d0c4136bf47ef283c16f80a4ae5b749c9ae`。本轮证据在 artifacts/gate4a/review-01/，含 candidate-manifest.json、previous-acceptance.json、gate4a.trx、node.log、frontend.log、browser.log、comparison.json、mix-browser.json 和截图。原始证据保留在上级目录。

Release 零警告和错误。全量后端 459/459、前端 30/30，均零失败、零跳过。前端打包通过，保留 Three.js 体积提示。实际 /live 入口验证三语提示、两策略对比与主会话隔离、Mix SPT 批次。两个策略和混合场景的全部 KPI 与上一候选一致。CLI 独立回放及六批长运行沿用前轮证据。本轮停止于第二次独立复审前。

## 初始验收

**PASS WITH KNOWN LIMITATIONS**。原始文件位于本机 artifacts/gate4a/。源码、场景和夹具按当前工作树检查，不能只取 Git HEAD。六批长回归在批次故障补测前启动，后续变更涉及新场景的批次恢复、统计和实验输入核对。最终完整测试包含新增故障与时间边界。

|检查|实际结果|证据|
|---|---|---|
|Release 构建|成功，0 警告、0 错误|build-release.log|
|后端|459 通过，0 失败，0 跳过，含原 448 项|test.log、gate4a.trx|
|前端|30 通过，0 失败，0 跳过，含原 28 项|node.log|
|前端打包|成功，Three.js 保留体积提示|frontend.log|
|Scheduling Lab|FIFO 六批、六片、12 次访问，1674 次提交|final-scheduling_lab、scenarios.json|
|Fab Production Mix|FIFO 六批、13 片、18 次访问，2699 次提交|final-production_mix、scenarios.json|
|回放|上述两场景独立回放的提交数、状态哈希一致，在线和回放均通过审计|final-*-replay、scenarios.json|
|旧六批|完成，30874 次提交，状态哈希与 3D.2-R 一致|six.txt 指向报告目录，日志同名加 .jsonl|
|浏览器|真实操作成功，主会话版本和哈希未变|browser.log、comparison.json、mix-browser.json、PNG|

## 业务验证

- G4A-01–10：SchedulingTests 实际创建生产会话。FIFO、PRIORITY、SPT、EDD、FAB_BALANCED 的首选分别为 a、c、b、d、c。双设备认领不同访问，已被承诺的设备进入拒绝列表。沿用原有故障、Hold、同刻关机和设备资格回归。
- G4A-11–17：前端投影测试覆盖运输期间唯一 WIP、未完工周期、CQT 预警及截止边界。后端用基准真实开工时间生成限值，恰好截止可开始，晚 1 µs 触发 Hold。暂停与恢复分支比较完整 Journal。浏览器在 245 与 310 µs 观察预警与超时。
- G4A-18–25：核对同配方不重复准备、切换耗时 24 µs、组批满载和不足批 55 µs 等待，按 PJ 限定唯一配方。每次访问一次加工，核对每片原槽。批中断 14 µs 后恢复，净加工时长与配方一致。
- G4A-26–34：两场景、旧六批、独立回放、断点、三语、暂停恢复、对比与切回 3D。浏览器第二场景选择 SPT，核对 18 个加工运行和三片满批。首轮探针曾按按钮颜色定位失败，换为实际控件后复验通过。

## 对比

同一 lab 初始输入，归一化策略名称后配置哈希相同。B−A 为绝对差，利用率用百分点。

|项目|FIFO|FAB_BALANCED|B−A|
|---|---:|---:|---:|
|完工批|6|6|0|
|总历时 µs|702|677|−25|
|平均周期 µs|584.67|427.33|−157.33|
|平均待派工 µs|177.42|110|−67.42|
|换型次数（含初始准备）|8|2|−6|
|换型时间 µs|192|48|−144|
|CQT 违规|6|0|−6|
|加工利用率|25.21%|26.14%|+0.93|

综合策略让高优先级 lot-c 和 lot-f 先加工，并在相同配方间保持连续性。lot-a 首次派工从 5 推迟到 461 µs。吞吐改善伴随等待重新分配，不代表其他产品组合也一定受益。

## 复跑

在项目根目录按用户指南准备 SDK。测试使用 Release。浏览器命令要求本机已有可用 Live 服务，端口按实际调整。选择全新的输出目录可保留原件。

```powershell
dotnet build FabTwin.sln -c Release -m:1
dotnet test FabTwin.sln -c Release -m:1
npm.cmd --prefix frontend test
npm.cmd --prefix frontend run build
node frontend/scripts/scheduling.mjs 7319 artifacts/gate4a/review
$cli='src/FabTwin.Cli/bin/Release/net10.0/FabTwin.Cli.dll'
foreach ($name in 'gate4a_scheduling_lab','gate4a_production_mix','gate3b_reentrant_fab') {
    $out="artifacts/gate4a/review/$name"
    dotnet $cli gate3b-run "scenarios/acceptance/$name.yaml" "$out.jsonl" --report-dir $out
    if ($LASTEXITCODE) { throw $name }
    dotnet $cli gate3b-replay "$out.jsonl" --report-dir "$out-replay"
    if ($LASTEXITCODE) { throw $name }
}
```

候选清单 candidate-manifest.json 的 files 按路径排序，文件内容以原始字节计算 SHA-256。sourceHash 为对 files 对象紧凑 JSON 的 UTF-8 字节再计算 SHA-256。清单不包含构建输出、会话数据和文档。新旧工作树变更一并保留。六批本轮比对既有基准，不把上轮独立六批回放计成本轮执行。
