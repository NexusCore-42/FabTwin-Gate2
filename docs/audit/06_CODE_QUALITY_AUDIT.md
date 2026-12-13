# 06　工程质量与维护成本

## 值得保留的约束

- src/FabTwin.Contracts/Gate2/MaterialContracts.cs 使用强类型 ID、位置和版本。SimulationEngine.Submit 对重复、过期命令检查，TransitionDraft 把计划和提交隔开。Kernel/SimulationEngineTests 验证观察者重入与持久化前失败。Architecture/ProjectGraphTests 约束项目引用。
- src/FabTwin.Cim/Rtd/FifoDispatch.cs 把排序规则和版本显式化，DispatchCandidate 携带拒绝原因。Gate3bMetamorphicTests 对无序集合重排、种子、加设备、加车、缩缓冲、延迟投片做变形测试。校验超出成功路径。
- Gate3bAudit.CheckProcessRun、CheckSettlement、CheckDeviceOccupancy 和 Gate3aAudit 保留独立核查价值。不可把这些断言全部改为调用被测业务谓词。

## 重点风险

|审查点|可核查事实|取舍与建议|
|---|---|---|
|编译边界与实际权限|Gate3bDispatchResources 实现 IProductionHost，同时读取 EapModule、EquipmentJobs、Fleet，判断可用性|项目图绿灯无法限制数据越权。将调度读模型、Host 查询、真值审计拆开，用禁止读取设备键的测试视图|
|职责集中|src/FabTwin.Cli/Gate3bAudit.cs 33,941 字节，既追过程与交付又统计 EquipmentTime。Gate2ScenarioConfiguration.cs 22,673 字节，EquipmentBehaviors 和 EquipmentJobs 各约 21 KB|优先按变更原因分离不变量、指标和装配。partial 切文件仍共享同一类型和私有状态。避免按行数机械拆分|
|重复与版本|Gate2ScenarioRunner 的 Fleet/Production 分支，AmhsModule 与 Fleet，设备事实在 C#、project-gate3b.mjs、TS 各自解释|保留旧场景读兼容，新增事实只走单一映射。版本化导出 schema，消费端用同一小型黄金样本做契约测试|
|类型与错误|EquipmentRequest.Service 字符串、JsonElement，EquipmentCommunication.Exchange 捕获 JsonException，未知服务拒绝，EAP 事务 Pending/TimedOut|集中注册服务、版本和负载类型，测试空和缺字段、未知版本、重复关联与部分送达。不要把超时折叠成执行失败|
|并发与恢复|SimulationEngine 保护写者且可取 checkpoint，JsonlJournal 持久化，SimulationReplay 重建|未验证多进程同写、现场断电、清盘容量和升级兼容。运行目录隔离，恢复先校验 manifest 和尾部，异常输出最后安全提交|
|日志与成本|Gate3bAudit 保存历史，EapState 数组累积，Gate3bDispatchResources 读取全账本。Studio 只保留部分事件|用 runId、commitSequence、factIndex、correlationId 串起查询。监测滞后、队列、字节与失败原因。先剖析再优化|
|配置和交付|global.json、Directory.Build.props、frontend/package-lock.json 已在仓。CLI README 不覆盖 3A/3B，package.json 无 lint，未发现 .github/workflows 或根许可证|补最小运行指南、CI 短用例与独立慢测、发布证据清单，开源前核实许可和资源来源|
|安全边界|当前是本地 CLI 和静态归档。loadStudioDataset.validateStudioDataset 检查 ID、时序和摘要格式，空 replay 仍过。投影重建可比哈希|格式、完整性、来源可信度分开。外部数据进入前限制尺寸、版本和来源，隔离运行目录。未来控制端按权限记录命令和操作者。本轮未做渗透、依赖漏洞扫描或生产安全认证|

## 验收导向偏差

scripts/Verify-Gate3bIntegrated.ps1 明确检查 6 批、150 片、72 访问、144 订单和双运行哈希，这是固定基准，不能验证任意配置。frontend/scripts/project-gate3b.mjs 写死输入路径，curateEvent 的 sampleKey 限制取样，非通用事件服务。browser-smoke.mjs:145–157 锁死 M1/M2 禁用 Play，当前 E2E 已失败。没有足够证据认定伪造接口、故意造假、永真测试或针对场景 ID 篡改内核结果。未做全量变异测试，不能排除弱断言。

最有效的 CI 改动是把“空轨迹仍显示正常”“丢启动应答后再次下发”“多载具竞争同一空位”“错误槽图仍授权”作为可明确失败的反例。先建立新旧回放契约分组，保留旧版本证据。
