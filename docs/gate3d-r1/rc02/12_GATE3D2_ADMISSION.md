# 12 阶段准入决定

**Gate 3D-R.1 RC02 — PARTIAL PASS**

**Gate 3D.2 — CONDITIONAL GO**

允许在用户确认后开展 Vacuum Cluster Tool & Environment Interlock 领域建模。RC02-013 的历史性能工程目标四次有两次未达标。四次历史证据均一致，未发现制造一致性失败。不得宣称历史性能稳定验收通过。Server / Persistence 负责对同一日志固定抽样复测，保留全量 proof 校验，分别观察冷建、前缀校验和局部回放成本。下一次无条件准入前需补齐稳定达标证据。任何历史等价性失败必须重新阻断。

## 准入范围

只批准下一阶段设备领域设计与实现。未启动该阶段，也不授权连接生产设备。原始审核两条反例已转为永久测试，合法单槽与多槽、拒绝原子性、作业终止及错误载具、新旧恢复入口、生产分类、跨设备 Mesh、六批和独立回放证据见 01–11。未发现尚未关闭的 P0 或阻塞性 P1。

## Gate 3D.2 — Vacuum Cluster Tool & Environment Interlock

1. 复用 Contracts、Simulation、Material、Equipment、EAP、CIM、AMHS、Persistence 以及 CLI 组合根，Server 与 Studio 保持会话和投影边界。
2. 保持单写者、整数微秒全序、原子 Fact、物料与预约唯一、故障实例新鲜度、工序只结算一次和历史只读。
3. 延用 Material 账本、载具原槽、逐片位置、Transfer 和在途预约，Host 只使用已观测证据。
4. 延用带 ID、版本和人工确认的恢复、剩余时间、失败关闭、MES Hold、原作业对账及检查点恢复。
5. 设计 EFEM、Atmospheric Transfer Module、Atmospheric Robot、Wafer Aligner、Load Lock、Vacuum Transfer Module、Vacuum Robot 的物理位置和末端地址。
6. 先定义源、目标、机器人、门和模块的原子预约、版本、释放顺序及中断保留，再允许并发搬运。
7. 分开环境、压力转换、Atmospheric Door 与 Vacuum Door 状态。定义合法开门和 Transfer Permission 的检查点，未知环境或冲突时禁止动作。
8. 多机械手交接每次只允许一个确认保管者。在途故障不得使晶圆瞬移、释放实际占用或复制到目标。
9. 保留 CH-01–20、E10、PS、跨设备对象、历史、六批原槽与独立回放回归，新增双门、错压、双臂争用和中断断点反例。
10. 在设计前评审 13 的未知结果语义、单臂迁移、历史成本与实机校准边界。先提交模型与反例，不在渲染层实现互锁。
