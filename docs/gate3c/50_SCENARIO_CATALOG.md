# 3C.8 场景目录与实验指南

所有预设读取 `scenarios/acceptance/` 下的版本化配置。初始化变换在 `src/FabTwin.Cli/LiveOperations.cs`，服务入口在 `src/FabTwin.Server/Program.cs`。会话保存实际 scenario.json，新建同场景不会沿用其他会话的物料、报警或订单。下表为复现实验的操作与预期，实际验收结果参见测试报告。

单批基础配置为 gate3b_single_lot.yaml。两台设备 etch-a、etch-b，两台 OHT，共享环形轨道。route-a 第 1 版绑定 etch-a 的 ETCH-R1。foup-a 有两片晶圆，初始槽为 5 和 7。预设扰动的注入时刻均以这份配置为准，修改工艺耗时后建议改用事件条件注入。

| 场景 ID | 初始条件与目标 | 推荐操作与验收条件 |
|---|---|---|
| single | 单批基础配置。观察已有生产指令直至完成 | 运行，跟随 foup-a，查看进站、读头确认、PJ、CJ、两次加工及返库。应有一次 Visit 结算 |
| manual | 单批基础配置移除种子 Lot，并增加一个接收位。独立完成投片 | 创建 LOT-001，选择 product-a、route-a、foup-a，先 Create 后 Release。确认创建时无自动投片，释放后两片均沿原槽位返回。另起会话可在 stock 2 接收新 FOUP 并按整盒数量投片 |
| six | gate3b_reentrant_fab.yaml。6 批 150 片、9 台设备、3 台 OHT，两条重入路线 | 加速运行，检查工序、WIP 和运输竞争。完整验收须核实 72 次工序结算、144 个运输订单和 1,800 次加工，不能仅看进度条 |
| carrier | 单批基础配置，1 µs 布置 etch-a 下一次身份验证不匹配 | 观察实际 Carrier 未变、验证失败、访问未放行和 MES Hold。检查恢复案例和原始查询。证据不充分时不得启动 |
| equipment | 单批基础配置，40 µs 在 ch-a 注入故障 | 查看暂停晶圆和剩余工作，清除故障，再运行。应保留中断前的工作量并完成生产 |
| loaded | 单批基础配置，11 µs 使 oht-a 载货故障 | 核实载具仍在 OHT 且通行资源保留。先恢复车辆，再恢复运输，继续运行后应完成原批次 |
| communication | gate3br1_hold.yaml。启动响应和完成报告同时丢失，早期完工核查预算为两次 | 运行到 AwaitingDisposition，核对物理完工与 Host 观测差异，批准查询原始作业并继续。应仅结算一次，不重新加工 |
| partial | 单批基础配置，52 µs 向后端发送中止原 CJ 请求 | 核对一片已加工和一片中断。依次检查物料、复核并按允许动作受控终止。不得接受正常完工 |
| contention | gate3b_transport_backpressure.yaml。两个 OHT、容量为 1 的共享区、独立阻塞载具 | 14 µs 请求占用目的货位，125 µs 请求释放。观察生产返库等待与资源变化后的恢复，确认无超容量或物料丢失 |

## 使用可重复的输入

1. 在 manual 会话中选择 etch-a，布置 processingStart 或 robotTransfer 故障，创建并释放一批晶圆。故障实际执行前先保存检查点。
2. 核对 EngineeringFaultArmed、业务触发事实、EngineeringFaultScheduled 和随后实际故障命令的次序。不能把已布置规则当成已经停机。
3. 从同一检查点恢复，比较事件位置与晶圆位置。断点之后新增的人工操作须以同一命令身份、版本和顺序再次提交，才能做严格的确定性比较。
4. 在另一个 manual 会话向已满的 buffer 1 下达手工运输，检查无可用位置时的等待原因。未分配时取消，随后选择空闲的 stock 2 验证运输与保管权交接。
