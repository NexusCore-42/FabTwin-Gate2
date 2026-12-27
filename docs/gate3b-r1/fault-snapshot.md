# Gate 3B-R.1-F 故障注入实验断点验收

## 使用方法

在仓库根目录运行以下 PowerShell 命令。每次新实验使用单独目录，避免覆盖历史记录。

```powershell
$out = New-Item -ItemType Directory -Path ("artifacts/fault-" + [guid]::NewGuid())
$scenario = "scenarios/acceptance/gate3br_minimal.yaml"
$rules = "scenarios/acceptance/gate3br_chamber_rules.json"
dotnet build src/FabTwin.Cli
$cli = "src/FabTwin.Cli/bin/Debug/net11.0/FabTwin.Cli.dll"
dotnet $cli gate3b-inject $scenario "$out/interrupted.jsonl" $rules --until 45 "$out/checkpoint.json"
dotnet $cli gate3b-inject $scenario "$out/interrupted.jsonl" $rules --resume "$out/checkpoint.json"
dotnet $cli gate3b-inject $scenario "$out/continuous.jsonl" $rules
dotnet $cli gate3b-replay "$out/interrupted.jsonl"
Get-FileHash "$out/*.jsonl"
```

`--until` 处理不晚于上限的执行及其派生注入输入。快照时间取实际提交边界。示例在测试时于 45 µs 暂停。配置或启动时序变化后，按真实暂停事实所在时点选取断点。测试自动从连续运行日志提取该时点。

## 恢复约束

- `StoredSnapshot.ExperimentState` 是可选字段，受快照内容哈希保护。普通快照省略该字段。实验指纹覆盖场景与完整有序规则集。
- 每条规则保存 ID、目标命中次数、实际匹配数、是否触发、是否已应用、待执行命令 ID 和剩余微秒。命令触发来源指向具体提交和事实索引。延迟命令的执行时间、顺序和载荷由原内核队列持有。
- 恢复先核对日志清单、初始输入、完整尾部及快照所在提交。使用已提交事实重算匹配计数，逐条比对注入命令、顺序和快照进度，再通过事实回放校验完整内核检查点。所有核验通过后才打开追加写入。校验阶段不投递命令。普通 `gate3b-replay` 无需规则文件。
- 快照必须对应日志当前末尾。恢复成功后日志已增长，不能再次用原断点续写同一日志。下方留存的 `interrupted.jsonl` 已续写完毕。普通 `gate3b-resume` 拒绝实验快照。
- 这里的触发器只处理设备故障、恢复和车队健康、端点及运输恢复命令。设备与物流案例没有人工处置案例 ID。若生产状态中存在 CIM 恢复案例，由领域快照保存其自身身份与版本。此处未验证通信和人工批准流程。

## 验收依据

`tests/FabTwin.Tests/Integration/FaultSnapshotTests.cs` 对以下四个边界逐项比较独立进程的连续执行、断点续跑和事实回放输出，校验完整 JSONL 字节、单次注入、单次加工完成、终态及不变量。

|断点|核验内容|
|---|---|
|第一个 FleetSegmentEntered|目标第 2 次命中，当前计数 1，尚未注入。续跑时第二次命中触发故障|
|FleetRecoveryRequired|载货故障保留 stock-to-a 轨段、shared 控制区许可、9 µs 剩余行程及运输预约。FOUP 保管权仍属 oht-a，晶圆仍在盒内|
|RobotWaferTransferPaused|整机故障导致搬运中断，剩余 1 µs。机械手位置与 Material 账本一致，保留相同目标、晶圆和预约 ID|
|ChamberWorkPaused|剩余加工 9 µs。故障已执行，恢复命令排队，剩余延迟 13 µs|

第 5 项反例分别更换规则集、修改匹配数并重算快照哈希、误用普通恢复入口。三次均拒绝，原始日志字节不变。

```powershell
dotnet test tests/FabTwin.Tests/FabTwin.Tests.csproj -c FaultSnap --no-restore --filter 'FullyQualifiedName~FaultSnapshotTests|FullyQualifiedName~FaultExperimentTests|FullyQualifiedName~ProductionCheckpointTests'
```

分项实测通过 8 项，失败 0 项，跳过 0 项，测试耗时 38 秒。该结果仅覆盖以上筛选范围。首次分项验证留档位于 `artifacts/gate3b-r1/fault-snapshot/`，含 TRX、腔室断点与两份对比日志、载货故障和机械手中断日志。腔室连续与续跑两份文件各 356874 字节，最终提交序号 153，SHA-256 均为 `695e8da10d0b1d7852a17d5f32a894b11952ef13bd202cf1bbc138d6ef5e0369`。后续领域版本变化时，应在同版本下重新生成一对日志并比对。
