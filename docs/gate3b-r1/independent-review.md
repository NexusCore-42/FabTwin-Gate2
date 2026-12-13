# Gate 3B-R.1 独立复审

审查基线为 b311f05 加本地未提交工作区，包含新文件。以既有 [3B-R 复审](../gate3b-r/44_INDEPENDENT_REVIEW.md) 及 [R.1 验收矩阵](acceptance.md) 为比较对象。仅新增本报告。构建、临时场景、断点和前端验证均在工作区之外的独立副本，未改原始证据。

**结论为 PARTIAL PASS。上次三个直接缺陷均已修复。生产异常完整处置仍未通过。** 当前最重要的缺口是访问操作结果未知时缺责任案例。允许并行设计 4A 的调度实验，不建议签发全面准入。未发现本轮反例存在重复加工或错误出站。

## 1　逐项裁决

|上次问题|复核结果|当前边界|
|---|---|---|
|启动和完工判定混用|通过原反例|src/FabTwin.Eap/JobReconciliation.cs 的 QueryOriginal、ResolveQuery 已区分目的，完工要求终态及片集。Running 只进入 Monitoring|
|无后续查询|通过原反例|不同查询编号并有次数、时间预算。超过预算可升级。仅 faults 非空配置对象存在时安排监护，详见长工序对照|
|人工处置未传至 MES|局部通过|完工失联能进入 AwaitingDisposition，授权后只查询原 CJ。身份、槽图、授权和撤权阶段未建案例|
|超时与挂起被界面漏掉|通过原反例|frontend/src/adapters/engineeringEvents.ts 使用明确目录。重新生成丢身份回执投影，实际调用 incidents(engineeringEvents(index)) 得到提交 56 HostRequestTimedOut Warning、58 LotProductionHeld Error|
|Host 私有读取|设备账本边界通过，物料边界需明示|src/FabTwin.Cli/HostReadView.cs 使用允许列表及独立 ResourceAuthorityView。HostIsolationTests 实际验证拒读。Host 仍能读取 MaterialModule.StateKey，MesEquipment.cs 用真值做成员检查。应明确它是授权的中央账本还是物理互锁，不能据此宣称 Host 仅知道通信结果|
|活性与故障断点|部分通过|Gate3bAudit.cs 的 CheckTerminal 增加 R16–R22。ProductionLiveness.Stalls 跳过有原因的 Held；未排空或已有恢复等待时不检查其他批的进展。FaultSnapshotTests 和 HostBoundaryTests 提供了断点证据，尚不能证明任意复合故障可恢复|

## 2　隔离复测与对照组

- dotnet build -c Release -m:1 -p:NuGetAudit=false 通过，0 警告 0 错误。dotnet test -c Release --no-build 实测 274/274，0 跳过，4 分 5 秒。未做依赖安全审查。

- 前端 npm test 17/17，npm run build 的 tsc 与 Vite 通过。FabViewport 分块 571.51 kB，仍有体积警告。
- browser-smoke.mjs 默认归档在 1440×900、1920×1080、2560×1440 各通过 14 项。第二套 interruption 首次并行运行发生端口 4197 冲突，串行重跑各通过 3 项，均无控制台错误。异常浏览器夹具覆盖腔室中断，身份丢包另用实际投影函数验证。
- 独立 Python 扫描 artifacts/gate3b-r1/normal/run-1/events.jsonl 和 concurrent.jsonl，检查提交连续、按访问与片号核对加工唯一、启动请求号和结算唯一。正常 30,874 提交、52,000 事实，异常 30,949 提交、52,007 事实。两份均为 72 个唯一启动、72 次唯一结算、150 片各 12 次加工。并发异常日志有一次启动对账和一次完工对账成功。
- normal 下 run-1、run-2、resume 三份日志 SHA-256 均为 58de8a377ce3ee0cd099f0f92fbfaa5513d73dd1c2e67c144ef52fd48cf43e50。并发异常日志为 c39cc55d6630532df4b2d97cc55809160ccb8657f5cab973da240edd5b3dd0d5。这是对原始运行证据的重新核验，没有在本轮 Release 上重新执行全部慢速双跑。acceptance.md 披露长测构建和最终代码有差异。

下表以 scenarios/acceptance/gate3b_single_lot.yaml 为模板，每项使用新文件和独立日志。命令为 dotnet src/FabTwin.Cli/bin/Release/net10.0/FabTwin.Cli.dll gate3b-run <新场景> <新日志>。除特别说明，delay=1、timeout=20，时间单位 µs。原始投片两片。查询数只计完工查询。

|输入|结果|含义|
|---|---|---|
|丢完工，首次查询分别在 1、10、50|4、3、1 次查询，全部 completed，每次加工 2 片并结算 1 次|旧 1 和 10 的空队列永久阻塞已消失|
|首次查询 0|完成，2 片、1 次结算|本轮额外边界|
|完工及查询回信均丢，首次查询 50|5 次查询后 awaitingDisposition，Held，2 片、0 结算|正常安全升级|
|启动回信及完工报告丢失，允许查询|启动与完工分别对账，2 片、1 次结算|无重复启动造成的重复加工|
|上述情况再丢查询回信|awaitingDisposition，2 片、0 结算|保留待处置状态|
|gate3br1_hold / gate3br1_authorized|前者挂起，后者 Closed 且只结算 1 次|可信场景的授权复核成功，不代表在线认证|
|丢 PJ 创建响应并阻断查询响应，同时配置丢完工|AwaitingDisposition，EngineeringReview|未实现创建不确定时的完整人工处置|
|四种端口事务分别丢回执|waitingForExternalInput，Held，0 待执行事件，0 恢复案例，均只有入站订单|见下一节|

## 3　仍需解决的三项边界

### P1　端口事务结果未知后缺少可执行处置

在上述模板 eap.definition 单独增加 dropResponseFor，取 host/visit/5/lot-a/1/0/1/ 加 VerifyingIdentity、VerifyingSlots、EnablingAccess、RevokingAccess 中任意一个。四组都只返回通用拒绝或超时原因。src/FabTwin.Cim/Mes/MesTransport.cs:123–126 把 BeforeHold 置空，只为创建 PJ/CJ、启动和加工阶段调用 OpenRecovery。MesModule.cs:122 要求 BeforeHold 非空才能普通 ReleaseHold。Gate3bAudit 的 R17 检查已存在案例，没有反向要求这些生产挂起必须有恢复责任人。故障面板可见并不能解除这个阻塞。

建议先覆盖撤权超时。用原载具、端口、关联代次和请求查询当前访问状态。确认已撤权且全片回盒才能继续一次出站。无法证明则打开有明确动作的复核案例。其他三种按对应验证或授权状态独立核实，拒绝与超时分别记录。验收覆盖换盒后的迟到响应、重复批准、恢复前后断点。

### P1　已中止的部分加工只能复查，不能形成最终处置

按上轮报告指令在 51 µs 发 job.control.abort，随后追加 gate3br1_authorized.yaml 的 130 µs 批准命令。案例进入版本 3，仍为 AwaitingDisposition，allowedAction 仍只有 QueryOriginalJob，原因为 Readback did not prove safe completion。MesRecovery.cs 的核实路径只接受 Completed。这一拒绝是正确保护，问题在于已经确认 Aborted 的作业仍只提供同一种查询。建议在确认中止后转为工程复核，保留逐片已加工与未加工清单、物料位置和批准历史。无需在此阶段自动返工。

### P2　长工序的监护策略与故障配置耦合

将 single_lot 的 processingDuration 从 10 改为 200，时域从 250 改为 1200。保留正常投片。无 faults 时 completed。仅增加空的 faults 对象后，在未注入任何消息丢失的情况下变为 awaitingDisposition，实际加工 2 片、0 结算。再给空对象设置 completionDeadline=50 也会在 8 次查询后耗尽预算。EapModule.cs:60–63 对 faults 存在与否采用两套逻辑。README 已说明该策略，故此属于容易混淆的实验设计，不是重复加工缺陷。建议把策略显式分离为工序级监护配置，并保证空故障集合与未注入故障对照组语义一致。

## 4　下一次验收

先用同一批次证明“撤权回执丢失、恢复核实、出站一次、逐片追溯、断点重放一致”。再增加另一个并发批次，确保该批仍可前进，单批阻塞原因可单独追查。最后对同一交付版本重跑完整验收。验收核心是安全、可进展、可解释三个条件分别成立。
