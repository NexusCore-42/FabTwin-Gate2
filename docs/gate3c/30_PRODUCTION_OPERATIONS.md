# 3C.4–3C.6 制造操作、设备、物流与故障工程

## 生产操作

在 My first wafer lot 会话使用 Create Lot，选择已有的 FOUP、产品和工艺路线版本。路线按设备组和腔室 Recipe 资格过滤。配方来自对应工序，不允许由操作员绕过路线覆盖。载具内每片晶圆均来自 Material 的当前槽图，现有物料要求整盒领用。选择 Create 将 Lot 保存为 Created，选择 Create & Release 或后续 Release 才会触发生产。一次会话中已用于 Lot 的 FOUP 暂不支持再次投片。

`LiveOperations.Build` 将浏览器操作转换为白名单命令。只有内核提交的领域事实会改变业务状态。所有字段位于命令 payload 内。外层命令还须提供 commandId、runId、expectedVersion。operator 与 reason 记录操作人员及实验原因。

| 操作 | payload | 领域边界 |
|---|---|---|
| admit-material | carrierId、quantity、owner、slot | 将 1 至 25 片新晶圆装入一只新 FOUP，放到允许入厂的空 Stocker 位置 |
| create-lot | lotId、product、routeId、routeRevision、priority、carrierId、quantity、autoRelease | 数量必须等于现有槽图占用数，默认不释放 |
| release-lot、hold-lot、release-hold、cancel-lot | lotId、version | MES 核对 Lot 版本、状态和保管条件。生产异常的 Hold 不能通过普通解除操作绕过 |
| authorize-recovery | caseId、version、action、operator、reason、confirmed=true | 按案例允许的动作申请核验、物料检查或受控终止 |

**入厂与守恒。** manual 基于单批场景，保留种子物料，在配置的 Stocker 增加一个可用于接收的槽位，加载时不投放种子 Lot。其仿真上限至少为 16,000 µs。新物料的晶圆编号按载具名及 -W01 至 -W25 生成，槽从 1 开始。不能通过浏览器提供任意位置或伪造晶圆清单。已有占用、载具预约、运输中的目的地、不可用位置和 MES 批次的返库位都会从可接收列表排除。Material 再次验证接收位置、载具及晶圆身份和容量。原子事实 ExternalMaterialAdmission 包含来源命令、操作员、原因、载具和完整晶圆清单。

Gate3aAudit 单独核对入厂事实与原始输入，只有匹配的入厂才扩大物料身份基线。后续移动沿用既有守恒和唯一位置检查。未实现出厂或报废，不允许删除物料。异常隔离保留当前物理位置和原工序证据。

## 设备与 AMHS

| 操作 | payload | 说明 |
|---|---|---|
| equipment-local、equipment-remote、maintenance-on、maintenance-off | equipmentId | 设备模块按当前运行状态判定是否允许 |
| equipment-fault、equipment-recover | equipmentId、reason、可选 cause | 恢复时须与既有故障原因一致，仅一个原因时自动选取 |
| chamber-fault、chamber-recover | 同上加 chamberId | 暂停与恢复遵循现有剩余工作时间模型 |
| query-carrier | equipmentId、portId | 发起 EAP 读取，物理值与 Host 已收到的值可以不同 |
| query-job、abort-job | equipmentId、controlJobId | 异步响应；中止可能造成部分已加工、部分中断 |
| transport | carrierId、目的地 owner、slot、可选 kind、priority、timeoutUs | 使用 MCS、Fleet 与 Material 的统一运输和预约路径。只能从未认领的库存发起 |
| cancel-transport | orderId、version | 限未分配的手动订单，不能干预生产订单 |
| oht-fault、oht-recover | vehicleId | 恢复车辆健康后，仍须核验被中断的运输 |
| recover-transport | orderId | 携带当前执行版本与 Material 确认位置，成功后由原执行继续 |
| set-endpoint | owner、slot、可选 kind、available | 设置端点能否接收搬运。已有实际占用不自动释放 |

## 故障触发和通信

立即触发使用 trigger=immediate。指定绝对虚拟微秒使用 trigger=atTime 和 atUs。在提交时已过去或超出场景上限的请求将被拒绝。当前支持以下条件。

| trigger | 目标 | 匹配依据 |
|---|---|---|
| processingStart | 设备或腔室 | ProcessingStarted 及设备和可选腔室身份 |
| robotTransfer | 设备 | RobotWaferTransferStarted，整机故障中断搬运 |
| carrierArrival | 设备 | FleetCarrierDelivered，目的端为所选设备 |
| hostRequest | 设备 | HostRequestSent 中的目标设备 |
| ohtPickup | OHT | FleetCarrierPickedUp 中的车辆身份 |

条件规则保存在 engineering/rules。LiveFaultRules 在原命令草稿完成后，将 EngineeringFaultScheduled 及后续命令与匹配事实共同提交。该批被拒绝时不会残留调度。规则只触发一次，实际故障命令仍可由设备或车队拒绝。检查点在触发前保存规则，在触发后保存已调度的命令。回放仅消费事实和日志中已有的排程。未触发的物理条件暂无单独撤销入口。

link-fault 使用 mode 选择一次通信扰动。可按 equipmentId 和 service 缩小作用范围，可通过 clear 解除尚未触发的单条通信规则。

- dropResponse、delayResponse、duplicate 在设备执行后扰动响应。delayUs 是绝对响应延迟，默认 40 µs。
- queryTimeout 仅拦截 Carrier、PJ 或 CJ 查询的响应。
- dropCompletion 丢弃设备下一条匹配的终态报告。要求已显式配置完工监护策略。manual 和四个受扰动的单批预设默认首次监护 100 µs、间隔 25 µs、最多 40 次、总预算 1,200 µs。
- carrierMismatch、slotMismatch、carrierReadFailure、unknownObservation 只改变一次读头或槽图验证的结果，不修改 Material。LinkFaultArmed、LinkFaultTriggered、LinkFaultCleared 记录规则变化。

## 验收证据

`tests/FabTwin.Tests/Integration/LiveOperationsTests.cs` 分项运行 21 项通过，0 跳过。结果在 `artifacts/gate3c/integration/operations-rules.trx`。包括真实手动投片、外部入厂及负例、篡改来源检测、MCS 背压和取消、四类读头扰动、四个故障预设、四类通信规则及六个触发时点。十项断点实验对比连续运行与恢复日志的每个字节。这些属于内核与领域集成测试，浏览器验收单列。
