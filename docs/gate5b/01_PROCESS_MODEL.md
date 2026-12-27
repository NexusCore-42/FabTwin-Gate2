# 模型及状态归属

以下均为加速仿真假设。代码见 [EtchModel](../../src/FabTwin.ProcessControl/EtchModel.cs)、[Quality](../../src/FabTwin.ProcessControl/Quality.cs)、[EtchModule](../../src/FabTwin.ProcessControl/EtchModule.cs)、[EtchBridge](../../src/FabTwin.Cli/EtchBridge.cs)。

每片从实际加工启动事实绑定作业、Visit、晶圆、腔室和 RMS Snapshot 摘要。冻结本片有效 RF，不回写配方。运行序号、种子、通道、采样序号决定噪声。暂停期间不计有效加工时间，12 个点按 floor(i × 加工时长 / 12) 分配，分段提交。温度 65 °C、压力 50 + 0.4d mTorr、流量 80 sccm、RF 为本片输入 W，分别叠加 ±0.2 的合成波动。无独立墙钟采集线程。

漂移场景 d = 0.25 × (序号 − 1) nm。实际深度 = 100 + 0.5 × (RF − 100) + d + 异常项 + ±0.22 nm 工艺噪声。压力异常索引 3–9 加 10 mTorr，深度减 7 nm。RF 索引 5 加 20 W 时深度增加 0.5 × 20/12 nm。深度取四位小数，1 µs 后提交含独立 ±0.12 nm 噪声的量测。压力缺失时量测无效。

FDC 仅检查采样。连续三点高于 55 或低于 45 mTorr、相邻 RF 差绝对值大于 12 W、压力缺失均告警。当前压力均值偏离 50 超过 1 且与前片偏差乘积大于 1 时通知漂移。严重异常冻结补偿，故障场景在安全回槽后阻塞续作或末片作业关闭，等待显式放行。普通场景只通知。

SPC 以有效量测为序。使用固定仿真基线 CL 100.05、平均移动极差 0.45 nm。I 界限为 CL ± 3 × 0.45 / 1.128，MR 为相邻差绝对值，首点空，界限 0 和 3.267 × 0.45。参考 [NIST Individuals](https://www.itl.nist.gov/div898/handbook/pmc/section3/pmc322.htm)。I 或 MR 越界、连续八点严格同侧、六点严格单调均记 OOC。仅超出闭区间 [95,105] 才记 OOS。同片多规则计一次。

量测提交后计算观测偏差 y − 100 − 0.5 × (RF − 100)，估计值为本次偏差与上次估计各半。请求 RF = 100 − 估计值 / 0.5。先限制单步 ±1.2 W，再限于 [86,114] W。Off 保持输入，MonitorOnly 记建议，Auto 在后继加工启动时消费。缺失和严重异常保持原值。按上下文限制复用，检查点保存已采样片段、统计历史和待用决策，回放应用事实。
