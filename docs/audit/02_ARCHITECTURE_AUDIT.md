# 02　架构判断

**稳定等级 L2，含局部 L3 行为。** 判据是能否在无 UI、受控扰动和信息不完整时独立解释每一次状态变化。依据见 [实测](08_TEST_AND_VALIDATION.md)。

|问题|实现与裁决|
|---|---|
|L0/L1 展示与联动|scene.ts.showFrame 用位置和许可时间画 OHT、Carrier，Inspector 读同一 frame。已有真实业务输入|
|L2 DES|SimulationEngine.Execute 对离散命令计划、提交，CLI 可无头执行，多次运行可比。没有从 requestAnimationFrame 到内核的写路径|
|L3 行为|设备作业、运输与 MES 有真实前置约束。但 Gate3bDispatchResources.ReadJob 读取设备内部账本，MesEquipment.AdvanceEquipment 用实物生成期望，信息不对称未成立。缺批准恢复、校准及独立观测|
|L4 联调|EquipmentCommunication.Exchange 接收类型化请求，未见 SECS 线格式、HSMS 会话或对端测试。不能承担接口验收|
|L5 决策|未见在线同步、现场时钟校正、数据质量分级、决策验证或生产写入控制|

**状态源的两个问题。** 单个运行内，Material 管位置，Equipment 管实作，MES 管访问，MCS 管订单，Fleet 管执行，EAP 管所知。按不同责任分账正确。SimulationEngine.Commit、CommittedEventBus 与 Reducer 形成提交边界，Studio 是另一份时点有限的缓存。风险在于业务借用审计员的全知视角，以及前端把终态对象用于过去时点。改变数据库无法解决此问题。

**时间与干预。** RunNext 是命令步，一步可能带有调度提交和多条事实。RunUntil 可停于界限，空闲推进可能额外写 Clock。Gate 1 快照与续跑已验证。Gate 3B 有 run/replay，无面向 Studio 的 pause/step/resume 写会话。useReplayClock 用 performance.now 驱动浏览，seek 取整到微秒，committedAt 取同刻末项。倍速能跳过可见中间态，无法改变已写日志。高帧率、后台页签、跨机器复现均未证明。

**未来接入条件。** 先分离世界真值、Host 所知和核查器。外部输入经版本化端口带 source、run、消息 ID、接收序号与时间策略，在命令边界接纳。断线重连必须比较未决事务和位置版本。只读接入优先。实时时钟追赶、超时和仿真暂停分属不同策略。适配器不得直接调 Reducer。以丢启动回执后加工已完成为第一道集成测试。

保留模块化单进程、命令屏障与现有日志。将 CLI 装配下的运行协调抽出供 CLI 和未来工作台复用。重构次序和边界见 [10](10_TARGET_ARCHITECTURE.md)。
