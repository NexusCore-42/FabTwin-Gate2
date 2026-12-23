# 08 最新候选完整六批

真实 HTTP 会话 246a5d58138c454caae509f8311b92ce。Server 的 six 解析为 scenarios/acceptance/gate3b_reentrant_fab.yaml，未使用 quick。以加速模式执行至 Completed，终帧虚拟时间 16,000 µs，最后一批完工在 4,685 µs。平均批周期 3,968.67 µs、工序周期 330.72 µs。场景为压缩时间的工程验收，不能按实厂产能解读。

|核查对象|在线及终态检查|
|---|---|
|Lot / Wafer|6 批全部完成，150 片唯一，Held、Failed、Cancelled、WIP 均为 0|
|路线与加工|2 条重入路线，每批 12 道，72 次不同访问，PJ/CJ 关联完成。每次 25 片，共 1,800 个唯一运行|
|保管|逐片对照工单原槽。foup-1 至 5 位于 stock 1–5，foup-6 在 buffer 1。每个位置与最后交付和配置 home 一致|
|物流|144 个订单及执行完成，三车 Idle，无活动执行、轨段或许可|
|设备|9 台无持片、腔室工作、活动故障或端口交接预约，未关闭恢复案例为 0，Wafer 和 Carrier 当前预约均空|
|独立回放|CLI 读取原 Journal 后，审计、提交序号 30,874、领域指标和 StateHash 全部一致|

StateHash 为 `319a3c87c1c317c23faf0d26e8febfc8d0c3b164a7848a2e33dfca3ef36d3bce`。Journal 共 359,113,697 字节，SHA-256 为 `58de8a377ce3ee0cd099f0f92fbfaa5513d73dd1c2e67c144ef52fd48cf43e50`。两项均与 RC01 报告相同。

日志在 frozen/artifacts/gate3c/sessions/246a5d58138c454caae509f8311b92ce/events.jsonl。阶段输出见 six.log、terminal.log、replay.log、long/six.json、long/terminal.json、long/replay/production-summary.json 和 long/comparison.json。历史抽样另见 06。
