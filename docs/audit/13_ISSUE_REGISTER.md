# 13　问题登记表

严重度按当前离线仿真用途判定。P0 为已证实的核心业务错误、状态不一致或严重架构缺陷，P1 影响工业真实性与扩展，P2 影响工程质量和维护，P3 为一般体验。**本轮未证实 P0**。不得把未覆盖路径当无风险。若将真值旁路用于真实设备验收，A01、A02 应阻止发布。工作量为首个可验收切片的估算人日，依赖与测试共享，不能简单求和。路径按 [01](01_PROJECT_AS_IS.md) 的项目根解析，实验见 [08](08_TEST_AND_VALIDATION.md)。

|ID|问题|严重程度|代码证据|影响|修复方案|工作量|验收标准|
|---|---|---|---|---|---|---|---|
|A01|MES 越过 Host 直接知道设备作业|P1|Cli/Gate3bDispatchResources.ReadJob、Rejection，Cim/Mes/MesEquipment.AuthoritativeJob|消息迟到时仍可能凭真值做决策，不能评估真实集成|分离审计真值、调度可知状态与 EAP 查询|5–8|隐藏设备私有键仍能正常跑，扣留完成观测时 MES 必须等或查询|
|A02|期望槽图与观测同源|P1|MesEquipment.AdvanceEquipment、EquipmentCommunication.InspectCarrier:139，shift 实验|无法独立制造生产槽图偏差|冻结放行清单，分离设备传感值与 MES 期望|3–5|期望 5、7，读到 5、11 必须拒绝且无 PJ，换片另验片号|
|A03|启动回执丢失后缺联合对账|P1|MesEquipment.NextEquipment、EapModule.Timeout，lost 两次加工、Held|未知执行结果无法直接安全恢复|按原 CJ 查询，记录证据与批准，禁止盲重试|5–9|丢包、重复、晚到三种扰动均无重复加工，确认后仅结算一次|
|A04|Gate 3B 无公开续跑命令|P1|Program.cs:22–25、Gate2ScenarioRunner.Production.cs|长场景故障恢复与交互暂停无完整路径|前移 4B 最小 checkpoint 与审计重建|5–8|运输、腔内、等待回执三个断点恢复与连续运行语义相同|
|A05|一般生产作业串行占用整机|P1|EquipmentJobs.JobAllowsWork、PlanJobStep、StartControl，Gate3bDispatchResources.Rejection|多腔、炉批与抽样产能结论失真|显式能力和工序执行策略，先做两腔共享机械手|9–15|可重叠加工但不重复占臂，炉批未满足条件不得启动|
|A06|单载具固定成员与返 Home|P1|MesModels.LotDefinition、ProductionLot.Home、MesEquipment.AdvanceEquipment|换盒、拆合批与直送受限，搬运成本偏向固定路线|引入有时效的成员及承载关系，返库作策略|8–15|换盒后片史连续，原盒无残留认领，基线仍可选择回库|
|A07|路线优先跳数|P1|Amhs/Fleet/FleetTopology.FindPredecessors、shortcut|选车 ETA 和周期可能偏差|保留 BFS 基线，增加按 Duration 的稳定最短路|2–4|无争用时选 2 µs，等权按固定 ID，旧策略可复现|
|A08|有限闭环诊断缺全局活性指标|P1|FleetReadiness、SimulationEngine.FindNext、FifoDispatch.Evaluate|极端负载下等待可能长期不被解释|等待图加释放来源、最大队龄和跨时刻进展监测|4–7|闭环、有限等待、故障等待和持续饥饿能分类|
|A09|协议能力限内部服务|P1|Contracts/Gate2/EquipmentCommunication.cs、EapModels.EapLink|不能验证联机或设备一致性|选版与独立适配，按 [04](04_SEMI_PROTOCOL_AUDIT.md) 建证据矩阵|10–20 加资料|独立对端正负向量、超时和重连通过，未验项明确|
|A10|片级历史查询与场景聚焦不一致|P1|project-gate3b.trackEvidence、layout.resolveSchematicId，提交 140|腔内片可能被定位到终态盒|增加逐提交物料索引，缺轨迹时禁用历史实物聚焦|4–7|33 µs 查 foup-1-w01 定位 clean-01/ch-a，36 µs 回盒|
|A11|缺轨迹集合仍通过前端验证|P2|loadStudioDataset.validateStudioDataset、scene.showFrame|空 replay 可隐藏车辆|校验必要轨迹、引用和首帧|1–2|空集合和非法 owner 被拒绝或明确降级|
|A12|浏览器测试与当前播放语义冲突|P2|browser-smoke.mjs:145–157、App.tsx:142|旧测试中断，后续断言无证据|区分归档播放和实时控制用例|1–2|两个视口完成倒带、暂停、变速、定位和无溢出检查|
|A13|历史扫描、重复反序列化与持久化成本未分解|P2|FifoDispatch.Evaluate、Gate3bDispatchResources.ReadReceipt、JsonlJournal.Append|长运行成本难预测|按阶段计时、内存采样，按版本建索引|3–6|同机至少三次报告耗时分布、峰值与日志量，优化前后同哈希|
|A14|CLI 集成职责与验收规则集中|P2|Gate3bAudit、Gate2ScenarioRunner.Production、Verify-Gate3bIntegrated.ps1|新增运行入口易复制规则|抽协调器，独立审计与统计，区分通用和基准断言|4–7|CLI 与测试共用运行边界，篡改交付证据应失败|
|A15|开源可复现入口不全|P2|CLI README、frontend/package.json、无根 README 和可见 CI|环境差异与未跟踪回放文件易漏交付|补 SDK、Node、数据来源、授权、快速与慢速检查说明|2–4|全新检出可一次运行小样本，慢测可独立重放|
|A16|高密度标签与时间窗语义弱|P3|Timeline.tsx、Inspector.tsx、workspace.css 和实测画面|演示路径不清，易把终值当游标值|焦点布局、按级显示标签、明确全窗指标|2–3|1440 和 1920 下可追一批，标明当前时刻和统计窗|
|A17|合成工时与配置缺校准证据|P1|gate3b_reentrant_fab.yaml、docs/gate3b-test-report.md 末表|吞吐数字容易误用|分离教学和校准配置，附来源、单位、适用区间|3–5 加数据|无校准时禁止标注产能预测，校准后对留出样本报告误差|
