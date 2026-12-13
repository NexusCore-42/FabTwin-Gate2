# 04　SEMI 适用范围与消息边界

## 标准基线

本次查阅 SEMI 商店公开标题、修订目录与公开摘要。审查锚点如下，E116 取页面历史列出的技术修订，不断言这些版本均为最新。

[E4-0923](https://store-us.semi.org/products/e00400-semi-e4-specification-for-semi-equipment-communications-standard-1-message-transfer-secs-i) · [E5-0725](https://store-us.semi.org/products/e00500-semi-e5-specification-for-semi-equipment-communications-standard-2-message-content-secs-ii) · [E30-0526](https://store-us.semi.org/products/e03000-semi-e30-specification-for-the-generic-model-for-communications-and-control-of-manufacturing-equipment-gem) · [E37-0222](https://store-us.semi.org/products/e03700-semi-e37-high-speed-secs-message-services-hsms-generic-services) · [E40-0226](https://store-us.semi.org/products/e04000-semi-e40-specification-for-processing-management) · [E84-0823](https://store-us.semi.org/products/e08400-semi-e84-specification-for-enhanced-carrier-handoff-parallel-i-o-interface) · [E87-0726](https://store-us.semi.org/products/e08700-semi-e87-specification-for-carrier-management-cms) · [E90-0726](https://store-us.semi.org/products/e09000-semi-e90-specification-for-substrate-tracking) · [E94-0226](https://store-us.semi.org/products/e09400-semi-e94-specification-for-control-job-management) · [E116-0726](https://store-us.semi.org/products/e11600-semi-e116-specification-for-equipment-performance-tracking)

**证据限制。** 未取得完整授权正文、对应子标准全文、设备接口说明书、独立线报文与对端测试向量。可确认的标准层仅为下表的主题范围。所有状态名、顺序、确认和故障路径均描述项目实现。标准强制性、条件转换、定时器、消息号、W 位、数据项、错误码、信号边沿与必选服务一律待验。docs/standards-mapping.md 提及的公开示例不能替代选版核验。未认定任何一项协议符合。

- 标准范围由上述目录限定。尤其 E84 属并行 I/O，不能用内部 SECS 请求代替信号验收。
- 设备侧差异须依据供应商接口文件建立 profile，包括支持服务、报告内容、配方约束、允许动作与恢复选项。哪些可配置仍须正文逐项确认。
- Fab 策略包括 FIFO、每访问建单对作业、返 Home、异常 Hold 和批准流程。
- 仿真假设包括等延迟、可丢回执、布尔验证位、单活动作业、内部字符串服务名和共享物料视图。

## 协议映射矩阵

H 表示 EAP/Host，D 表示设备，A 表示搬运侧。请求行均走 H→D EquipmentRequest，D→H EquipmentResponse，按 RequestId 关联，Pending 到 Accepted、Rejected 或 TimedOut。表中“无”表示没有实际 SECS 报文。代码基准目录为 src/FabTwin.Equipment，测试简称 HCT 为 tests/FabTwin.Tests/Eap/HostCommunicationTests.cs，G3 为 Integration/Gate3bScenarioTests.cs，CO 为 Eap/CarrierProjectionOrderingTests.cs。

|业务触发与归属|标准主题|项目迁移、方向、确认与异常|SECS 消息|实现|覆盖与差距|
|---|---|---|---|---|---|
|连接串行链路|E4 SECS-I|无连接或重传状态|无|Contracts/Gate2/EquipmentCommunication.cs 只定义内部端口|无链路测试。若仅对接 HSMS 可明确排除|
|事务收发|E5 SECS-II|H 发服务名和 JSON，D 回接受标志，超时可先于回复|无|EquipmentCommunication.Exchange、Eap/EapModule.cs 的 Send/Deliver/Receive/Timeout（项目目录 FabTwin.Eap）|HCT 丢响应后另查。无数据项编码、主次事务匹配向量|
|会话建立与断开|E37 HSMS|Configure 建立单个 EapLink，Delay、Timeout 为仿真时间|无|FabTwin.Eap/EapModels.cs|配置成功不证明已建会话，缺独立对端、重连与未决事务处理|
|通信、控制和远程启动|E30 GEM|未见 Communication State。Local/Remote 分离于 Up/Down。D 仅允许满足 Remote 等前置的 CJ 启动|无|EquipmentModels.cs:7–19、EquipmentJobs.StartControl|EquipmentTests 独立控制与维护，HCT 作业。完整 online/offline 和通用 Remote Command 未证|
|设备加工与故障|E30、E116 性能跟踪|D 在 setup、processing、paused、idle 间变化，故障暂停，旧完成无效|无|EquipmentModule、EquipmentReducer、Cli/Gate3bAudit（FabTwin.Cli）|EquipmentTests、G3。加工利用率不是独立 EPT 报告或状态时间模型|
|设备事件与报警|E30|D→H StageReport，Report 去重，故障产生内部 Fact，未见独立标准确认|无|EquipmentJobs.ChangeJobs、EapModule.Report|CO 延迟乱序。缺 Collection Event 动态报告、Alarm 建立/清除及主机确认验证|
|配方资格与管理|E30、E40 相关|D 校验 RecipeId 和腔资格，未知拒绝|无|EquipmentJobs.TryExchangeJob、EquipmentResources|HCT JobsRejectInvalidMaterialUnknownRecipesAndDuplicateIdentifiers。无程序上传下载、内容版本与审批证据|
|交接与释放|E84|A↔D 逻辑准备、进行、释放或待恢复，物料移交与订单结算分离|不适用|E84Endpoint、FabTwin.Amhs/Fleet/FleetHandoff.cs|Gate3bE84InterlockTests、gate2_e84_timeout.yaml。未验真实 I/O 时序|
|停靠、关联、模式|E87|从物理占位派生 Carrier，D 有 Ready/Busy/Blocked、Manual/Automatic，H 可读或设模式|无|EquipmentCommunication.InspectCarrier、ChangePortMode|CO 防离站后旧到达。缺经正文核验的 Association、Transfer、Access Mode 全转换表|
|到达后身份核验|E87|H 给期望 ID，D 比对当前载具，失败拒绝，后续不可授权|无|VerifyId、CurrentVerification|HCT wrong-id 有负例。读码失败、未知码、人工处置不足|
|槽图与访问许可|E87|身份成功后 D 比较占槽序列，重验清访问，双验证才准入，完工 H 撤销|无|VerifySlots、ChangeCarrierAccess|HCT wrong-slots、premature-access。AccessGranted 不能等同完整 Accessing 状态，生产期望同源|
|创建 PJ|E40|验证且允许访问，H 指定载具、片集、配方，D 建 Created 或拒绝|无|EquipmentJobs.TryExchangeJob、HasVerifiedCarrier|HCT 非法材料、重复 ID。未验标准服务与暂停恢复子状态|
|组合与启动 CJ|E94|D 检查同载具、未关联、Created 的 PJ，绑定并排队，队首获资源后运行|无|EquipmentJobs.cs:72–100|HCT 多 PJ 按序。生产路径未覆盖复杂组合和独立控制异常矩阵|
|逐片搬运、处理与报告|E90、E40|D 取片、加工、回原槽，按操作累积 Processed，H 可 LocateWafer，位置上报可能滞后|无|EquipmentJobs.PlanJobStep/ContinueJob、EquipmentCommunication.LocateWafer、EapState.SubstrateHistory|HCT 位置领先投影、部分失败。没有独立完整 Substrate Processing 状态机|
|完成、失败和出站|E40、E94、E87 与 Fab 策略|D EndJob 完成或失败/中止，MES 核全片与运输，失败 Hold；报告无独立线确认|无|EquipmentJobs.EndJob、MesEquipment.NextEquipment/JobError|G3、HCT。丢启动回执仍加工，未形成安全对账闭环|

## 关联性裁决

**内部有真实互锁，Host 证明不足。** MesEquipment.AdvanceEquipment 按身份、槽图、访问、PJ、CJ、启动推进。EquipmentJobs 对材料和资源重新验证，ContinueJob 按 operation 匹配，EndJob 保留已完成子作业。MES 再核验加工集合、回盒和返库交付。此链强于四个孤立枚举。

两处破坏独立性。其一，src/FabTwin.Cim/Mes/MesEquipment.cs 在 VerifyingIdentity 分支读 ledger.ReadSlotMap，EquipmentCommunication.cs:139 又读 material.ReadSlotMap。直接调用错槽负例有效，但生产流程缺独立的预期与传感观测。其二，src/FabTwin.Cli/Gate3bDispatchResources.ReadJob 从 EquipmentJobs.Key 反序列化，MES 的 AuthoritativeJob 可先于 Host 得知事实。核查器可用真值，联调模式须要求带版本的上报或查询。丢包试验见 [08](08_TEST_AND_VALIDATION.md)。

## 图 5　建议的仿真与协议交互

```mermaid
sequenceDiagram
 participant H as MES / EAP
 participant P as Profile / Adapter
 participant K as Kernel
 participant D as Device / Material
 participant A as Audit
 H->>P: 带期望清单的意图
 P->>K: 接纳事务与超时
 K->>D: 有序执行
 D-->>K: 验证与作业事实
 K-->>A: 真实提交
 K-->>P: 可上报的观测
 alt 回执收到
 P-->>H: 按事务关联更新投影
 else 回执缺失
 P-->>H: 结果未知
 H->>P: 查询原作业及物料
 P-->>H: 版本化证据或保持挂起
 end
 H-->>A: 观察结果供比对
```

Gate 5A 首批交付应固定授权版本和设备 profile，建立规范要求、向量、方向、允许状态、应答、超时、异常与测试 ID 的双向索引。先测一条服务的成功、拒绝、重复与断链，独立对端验收后才扩大覆盖。
