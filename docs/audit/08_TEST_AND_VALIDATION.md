# 08　独立测试与验证记录

2026-12-12，Windows，SDK 10.0.401，Debug net10.0，Node v24.22.3，Python 3.10.8。把 git ls-files --cached --others --exclude-standard 中的工作树内容和现有 frontend/node_modules 复制到独立目录，构建和运行均在副本。未重新联网安装、未用旧 dist。下面是复现说明，运行需采用全新输出目录。本文未收录本机用户名、原始大日志或私有配置。

## 构建与自动化

|项目|本轮结果|范围|
|---|---|---|
|.NET build|通过，0 警告 0 错误|普通沙箱并行构建两次提示失败但 0 错误，无可靠诊断。独立副本在沙箱外串行成功，未确认原因为并行或沙箱。关闭 NuGetAudit，不能作为依赖安全结论|
|dotnet test|231 通过、0 失败、0 跳过，4 分 47 秒|同一 xUnit 程序集含单元、架构、集成、CLI、变形测试。未将这些分组重复相加|
|npm test|9/9，363 ms|归档、布局和选择等，未覆盖全部新回放路径|
|npm run build|tsc --noEmit 与 vite build 成功|1,600 模块，Vite 5.21 s，FabViewport 570.62 kB，gzip 147.02 kB，超过默认 500 kB 提醒|
|Lint|未执行|package.json 无 lint 脚本，未发现仓级专用命令。类型检查不算 lint|
|Chrome E2E|FAIL|沙箱 Chrome 退出 4294930433，沙箱外在 1440×900 加载并截图后旧播放断言失败，后续流程和第二尺寸整套未完成|
|独立浏览器探针|局部通过|使用 scripts/studio-browser.mjs 的 withBrowser，倒带、播放、暂停、跳转和独立检查如下|

在隔离副本根执行，PowerShell 示例。第二次运行时改用新输出名称。前端预览需另开进程并保持运行。

```powershell
dotnet build -m:1 -p:NuGetAudit=false
dotnet test --no-build --logger "trx;LogFileName=review.trx"
$cli = 'src/FabTwin.Cli/bin/Debug/net10.0/FabTwin.Cli.dll'
$f = 'scenarios/acceptance/gate3b_single_lot.yaml'
dotnet $cli gate3b-run $f first.jsonl --report-dir first-report
dotnet $cli gate3b-run $f second.jsonl
Get-FileHash first.jsonl,second.jsonl
dotnet $cli gate3b-replay second.jsonl
dotnet $cli run scenarios/acceptance/gate1.yaml whole.jsonl
dotnet $cli run scenarios/acceptance/gate1.yaml split.jsonl --until 5 --snapshot cut.snapshot
dotnet $cli resume scenarios/acceptance/gate1.yaml split.jsonl cut.snapshot
dotnet $cli compare whole.jsonl split.jsonl
Set-Location frontend
npm.cmd test
npm.cmd run build
node node_modules/vite/bin/vite.js preview --host 127.0.0.1 --port 4273 --strictPort
# 在副本 frontend 的第二个终端
node scripts/browser-smoke.mjs --url http://127.0.0.1:4273/ --output ../browser2
```

## 场景矩阵

替换 $f 为 scenarios/acceptance/gate3b_下表后缀.yaml。采用 Stopwatch 包裹 dotnet DLL 调用含进程启动和标准输出写文件。Gate2ScenarioRunner.Production.cs:22–35 的 RunProduction **自带全量 ReplayModel 和审计**，且核对在线与回放 checkpoint 和日志位置。因此墙钟不能当纯仿真耗时。每行第一轮单样本，同时有其他测试负载。退出 4 表示业务未完成，预期阻塞试验按预期状态判断。以下实际运行均 invariantsPassed=true。

|后缀|退出码与状态|Lot / 场景总片数|提交|墙钟 ms|JSONL 字节|
|---|---|---|---:|---:|---:|
|single_lot|0 completed|1 / 3|169|2291|423095|
|fifo_contention|0 completed|2 / 2|292|2681|692433|
|reentrant_lot|0 completed|1 / 1|287|2769|682929|
|equipment_fault|4 recoveryRequired|1 / 1|102|1691|234949|
|blocked_production|4 blocked|1 / 1|20|1016|38878|
|transport_backpressure|0 completed|1 / 2|217|2443|492181|
|reentrant_fab_quick|0 completed|6 / 12|14275|240384|38487967|
|reentrant_fab|0 completed|6 / 150|39854|3459637|408372818|

single_lot 配置 2 台、2 车，仅 etch-a 为目标，Lot 只加工 2 片，第三片在另一盒。fifo_contention 两批共享派工，reentrant_lot 两次访问同机，各 4 个运输订单。快速六批 9 台、3 车、72 访问、144 单、pendingCount=0。Gate3bScenarioTests:101 读取 quick，不能把 231 项通过当成完整 150 片验收。

额外按相同配置各三次，启用 --report-dir，包含额外报告写入，其他负载存在，未扣启动开销。下表后两列为内部 performance-baseline.json 的分阶段中位数。

|场景|三次总墙钟 ms|模拟 ms|回放与审计 ms|
|---|---|---:|---:|
|single_lot|2196 / 2309 / 2219|1352.1|444.7|
|fifo_contention|2795 / 2901 / 2672|1750.3|584.0|
|reentrant_lot|2629 / 2552 / 2535|1674.3|513.6|

wall ms 包含虚拟时间之外的 I/O，JsonlJournal 有 Flush(flushToDisk: true)，不能用少数点拟合线性扩展或断言瓶颈。

## 独立变体与最小复现

每次从原始 single_lot 复制新的 YAML，只改本行，再执行 gate3b-run，使用新的日志名。查看输出 status、visits、orders、pendingCount、invariantsPassed 以及日志中对应 Fact。所有变体不变量均为 true。

|试验|最小差异|实测及判断|
|---|---|---|
|一车|从 vehicles 移除 oht-b|2 设备、1 车，completed，169 提交，3870 ms|
|一机一车|在一车基础上再移除设备 etch-b 及端口端点 lp-b，保留拓扑|completed，167 提交，2214 ms。不可据单次差异推断加车提速|
|端口满|foup-b 的 BufferSlot/buffer/1 改成 LoadPort/lp-a/1|4 blocked，20 提交，0 订单，888 ms。无目标泊位时未超分|
|长时域|untilMicroseconds 从 250 改为 1000000000000|0 completed，169 提交，1928 ms。只有空闲跳时，不能称持续负载耐久测|
|槽位改变|wafer-a-second 从 7 改为 11，Lot 成员不改|原与新均 completed，日志 expectedOccupied 从 [5,7] 随之变成 [5,11]。说明无独立期望，不构成显式错图被错误放行的证据|
|回执超时|eap.definition.timeout.microseconds 从 20 改 1，delay 保持 1|waitingForExternalInput，Held 在 VerifyingIdentity，0 次加工|
|仅丢启动回执|eap.definition 增加 dropResponseFor 字符串 host/visit/5/lot-a/1/0/1/StartingJob|waitingForExternalInput，Held，2 次 ProcessingCompleted，只有入站订单，pendingCount=0。安全阻塞成立，未验证人工恢复|
|路由代价|segments 加 short-1 从 stock-node 到 buffer-node，short-2 从 buffer-node 到 port-a-node，各 travelMicroseconds=1、capacity=1，无 zone|completed，首个 FleetSegmentEntered 仍为 stock-to-a，10 µs。验证少跳优先，未实现按行程时间选路|
|CJ 中止与 PJ 中断|将 commands: [] 换成下段，分别取 34、40、51|三次均退出 4，waitingForExternalInput，Held，Host abort.，仅一个订单，pendingCount=0，ProcessingCompleted 次数依次为 0、0、1。未证明独立 PJ 暂停服务|

```yaml
commands:
  - id: test-abort
    atMicroseconds: 51
    phase: domain
    type: eap.send
    target: eap/host
    payload: {"requestId":"audit-abort","equipment":{"value":"etch-a"},"service":"job.control.abort","payload":{"jobId":"cj/visit/5/lot-a/1/0/1"}}
```

其他反例由本轮完整套件实际执行，可用 dotnet test --no-build --filter "FullyQualifiedName~HostCommunicationTests" 换类名定位。HostCommunicationTests.VerificationRequiresIdentityAndAnExactSlotMapBeforeGrantingAccess 发送错误 ID、槽 2 对真实槽 3、过早授权和正确重试。Gate3aStorageScenarioTests 覆盖 Stocker 与 Buffer 满载，Gate3aRecoveryScenarioTests.ALoadedFaultWithoutCorrectiveInputRetainsTrackAndCarrier 核对载货故障。FleetReadinessTests 覆盖闭环和途中快照，Gate3bProductionTests.HostAbortWithOnlyOneWaferProcessedHoldsProductionWithoutAnOutboundOrder 覆盖部分加工。未拿代码中存在的测试名代替执行结果。

## 确定性和归档

single_lot，seed 928 两次 SHA-256 均为 8C82A161B3B54D61B1A5CDD62B1101ACD8E84D6310F6315D18AA228B1C93CD9D。两次运行及另一次 gate3b-replay 的 stateHash 均为 1870e59bf27e11c34479d47d8dbf13aee70015022637c18e0546aa27f0805386，checkpointHash 也相同。Gate3bMetamorphicTests.ASeedChangeWithoutRandomConsumersChangesTheManifestOnly 说明该证明的局限。Gate 1 在 5 µs 截断并续跑，compare 返回 equal=true，最终时刻 20，11 提交，仍有一个未来事件。从这项结果不能外推生产域交互暂停。

历史 artifacts/gate3b/integrated/events.jsonl.zip 用 Python zipfile 独立流读。校验相邻 previousHash、连续提交号、解压后文件 SHA-256，未逐行重算 C# 规范化摘要。总计 39,854 提交、60,980 事实，SHA-256 为 54875e0605676dd7c014b86cdfb2b5e962b2bd32470f93cef7c9a2262b58c718。独立检查用 material.seeded 建两个 ID→位置表，对每次 wafer-transfer-started/completed 的 moves 核 from、更新 to、检查 150 个不同位置，核 reserve/releaseId 的片号。对 288 次载具移交检查来源、6 个不同位置以及 Studio 同提交位置。ProcessingCompleted 要求片在该设备 ChamberSlot 且 (correlationId, wafer) 唯一。实测 1,800 个不同组合、每片 12 次、最终全回原位、未结片预留 0。此独立检查没有模拟所有设备内部条件。

**本次新跑完整 150 片。** 使用 gate3b-run scenarios/acceptance/gate3b_reentrant_fab.yaml reentrant_fab.jsonl，9 设备、3 OHT、6 批、6 盒。总墙钟 57 分 39.637 秒，含内置回放与审计。72/72 访问和 144/144 订单状态 Completed，pendingCount=0。Get-FileHash 得到与上文解压历史日志完全相同的 SHA-256。因此前述逐片复核也适用于新生成的同内容日志。摘要与 artifacts/gate3b/production-summary.json 比较，stateHash 为 55e322d32e7cdec5f7b9d091060796571ef21e9f55ca5380b6123d829a784b30，checkpointHash 为 a6869fa0e7e0e20b8f05c563081e9306bf1a2798c1608e9cbdab1f31faee6dc6，journalHash 为 dc018ac092f9726b77babb959fc0c172d7bc14c6fc14f8dbb34e9e82a65ac493，三项均相等。journalHash 是日志链字段，与整文件 SHA-256 有别。没有为本次完整运行另启第二次新跑和独立 gate3b-replay 进程，未重走 Verify-Gate3bIntegrated.ps1 全套。

## 浏览器复核

在副本运行 node frontend/scripts/project-gate3b.mjs，投影前后 JSON 文件 SHA-256 同为 C8B728C55C69DEDD1FC31BFD8569C24C292C6A90A99E71B9295FC4154FCDCD61。浏览器旧断言在 browser-smoke.mjs:145–157 要求 Play disabled，当前 App.tsx 提供 Play replay。实际测试失败应通过更新测试契约解决，保留实时操作不可用断言。

独立用 withBrowser 进入 /#/workspace，读 Replay position，点 Rewind to start、Play replay，约 1.2 s 后 Pause replay，再隔 0.5 s 读值。1440 宽为 16000→0→213→213，1920 宽为 16000→0→178→178。仅验证推进和暂停，不用自动化耗时估算帧率。独立切换 1×、64×，播放约 0.8 s 请求暂停，视口分别读 100、5794 µs，再 seek 至 33 均显示 33。此验证不证明每一帧都相同。

滑到 33 µs，搜索并选择 foup-1-w01。实测 Inspector 给 See archived properties below，Archive end 标示 Carrier Slot 和 foup-1 · 1。历史日志实际在提交 135/140/145/149，即 30/32/34/36 µs 依次为机械手、clean-01/ch-a、机械手、回盒。缺少历史片位置已复现。另在内存调用 validateStudioDataset({...data,replay:{}}) 被接受，删除字段或反转 oht-1 顺序被拒绝。详见 [07](07_UI_UX_AUDIT.md)。

未验证生产系统、真实协议、跨机跨平台重现、持续多日负载、极限规模、真实节拍与故障分布。性能只针对当前副本及环境。
