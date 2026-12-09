# FabTwin Gate 3B 实施与验收

Gate 3B 将已提交事实串起 MES、FIFO RTD、MCS、AMHS、EAP 和 Equipment。生产配置只提供初始物料、路线、设备和外部干预。Carrier 与 Wafer 的实际位置始终以 Material 为准，生产编排以已提交交付和逐片加工为推进依据。

## 源码

| 内容 | 实现 |
| --- | --- |
| 投片、访问及工序结算 | [MES](../src/FabTwin.Cim/Mes/MesModule.cs) · [OperationVisit](../src/FabTwin.Cim/Mes/OperationVisit.cs) |
| FIFO 与提交前复核 | [FIFO](../src/FabTwin.Cim/Rtd/FifoDispatch.cs) · [MES 派工](../src/FabTwin.Cim/Mes/MesDispatch.cs) |
| 运输、作业和回库证据 | [MES 运输](../src/FabTwin.Cim/Mes/MesTransport.cs) · [MES 设备](../src/FabTwin.Cim/Mes/MesEquipment.cs) |
| 主机行为及物理出站安全 | [生产适配器](../src/FabTwin.Cli/Gate3bDispatchResources.cs) · [Equipment 作业](../src/FabTwin.Equipment/EquipmentJobs.cs) · [E84 交接](../src/FabTwin.Equipment/E84Endpoint.cs) |
| 配置、运行与事实审计 | [Schema 4](../src/FabTwin.Cli/Configuration/Gate3bScenarioConfiguration.cs) · [生产运行](../src/FabTwin.Cli/Gate2ScenarioRunner.Production.cs) · [Gate3bAudit](../src/FabTwin.Cli/Gate3bAudit.cs) |

## 综合布局

两个产品使用各自路线和配方，配置七个设备组、九台 Equipment、三台 OHT、有限 Stocker 和 Buffer、共享控制区。两条路线均为 12 道访问，包含 CLEAN、LITHO、ETCH 和 METROLOGY 重入。各 Lot 持有独立 FOUP 和固定来源货位。综合场景 25 片每批，共 150 片。全量自动化中的快速变体保持相同结构，每批使用 2 片。

| Lot | 投片（µs） | 完成（µs） | 已结算访问 | 实际加工运行 |
| --- | ---: | ---: | ---: | ---: |
| lot-a001 | 5 | 3,141 | 12 | 300 |
| lot-a002 | 5 | 3,374 | 12 | 300 |
| lot-a003 | 7 | 4,422 | 12 | 300 |
| lot-b001 | 5 | 3,956 | 12 | 300 |
| lot-b002 | 6 | 4,201 | 12 | 300 |
| lot-b003 | 7 | 4,668 | 12 | 300 |

六批 Lot 共完成 144 张业务运输订单。原始日志包含 39,854 次提交、60,980 条事实、1,045 次轨段进入及等量退出。每次逐片加工与 Visit、配方和出站交付的关联可从工序历史和事实报告核对。

## CLI

```powershell
dotnet build FabTwin.sln
dotnet test FabTwin.sln
$cli = 'src/FabTwin.Cli/bin/Debug/net10.0/FabTwin.Cli.dll'
$scenario = 'scenarios/acceptance/gate3b_reentrant_fab.yaml'
dotnet $cli gate3b-run $scenario gate3b-a.jsonl --report-dir gate3b-a-report
dotnet $cli gate3b-run $scenario gate3b-b.jsonl --report-dir gate3b-b-report
dotnet $cli gate3b-replay gate3b-a.jsonl --report-dir gate3b-replay-report
pwsh -File scripts/Verify-Gate3bIntegrated.ps1 -FirstJournal gate3b-a.jsonl -SecondJournal gate3b-b.jsonl -FirstSummary gate3b-a-report/production-summary.json -SecondSummary gate3b-b-report/production-summary.json -ReplaySummary gate3b-replay-report/production-summary.json -InvariantReport gate3b-replay-report/invariants-report.json
```

日志路径需要是新文件。退出码 0 表示完成，4 表示已经报告未完成或异常运行终态，1 表示配置、持久化、初始化或不变量错误。待外部处置、资源阻塞、恢复、死锁和运行到时限均有独立状态。

综合日志随验收交付为 [events.jsonl.zip](../artifacts/gate3b/integrated/events.jsonl.zip)。解压后可用 `gate3b-replay` 直接读取 `events.jsonl`。验收脚本对解压后的原始日志比较 SHA-256。另有可直接查看的 [单批 JSONL](../artifacts/gate3b/single-lot/events.jsonl)。

## 后续边界

Gate 3B 的中转策略逐站回到明确的存储货位。固定路线和 FIFO 使用已有资源约束。安全 Hold 留下物料与作业证据，已失败作业的返工和批准恢复仍需后续域模型。完整运行中快照续跑与配方生命周期留在 Gate 4B。设备与通信接口仍是行为级仿真。

150 片场景的原始日志为 408,372,818 字节，压缩归档为 68,254,071 字节。设备作业变更事实携带版本化作业账本，构成日志体积的主要部分。大规模历史回放的内存和耗时基线见交付报告。

Gate 4A 的进入条件是本轮验收证据获审查确认。后续生产优化可从 FIFO 基线比较 WIP、CQT、Setup 和 Batch 策略，同时保持当前的运输、加工及结算证据链。
