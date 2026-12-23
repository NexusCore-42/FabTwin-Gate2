# 11 六批候选验收

运行目录 artifacts/gate3d-r/r1-closure-01/ui01，证据 artifacts/gate3d-r1/rc01/long。服务端口 7471，run 49cfbe4d39e84e839b07a2073ffa0917，seed 928，gate3b_reentrant_fab.yaml（文件摘要 67f2075b7b1bb536a8dbf8ea2bf085dcd3a922a3b89012dc883dd849b3d2bfac）。未使用 quick 配置。候选启动后未改动领域代码、服务或前端构建，只增加测试与验收脚本。清单见 delivery-manifest.json。

|核验|实测|
|---|---|
|生产|6 批全部 Completed，150 片，WIP、Held、Failed、Cancelled 均为 0|
|工序|2 条路线，每批 12 个不同步骤，共 72 次终态访问；对应 PJ/CJ 完成，1,800 个不同加工运行 ID|
|物流|144 个订单与 144 个执行完成，三车 Idle，无执行指派、通行许可或轨段占用|
|保管|前五个 FOUP 在 stock 1–5，第六个在 buffer 1。逐片核验最终位置、每个加工清单原槽、所属载具、唯一位置及末次交付点|
|资源|9 台设备无持片搬运或腔室工作，无端口交接或活动端口预约，Carrier 与 Wafer 当前预约均空|
|独立检查|terminal.json 记录明细。首次脚本错误地要求全部 Stocker，保留 terminal.log。按实际配置和交付记录修正检查后 terminal2.log 通过|
|结束|最后批次完成 4685 µs，30,874 个提交。业务完成和仿真时限分别记录|
|回放|CLI gate3b-replay 从原始 Journal 读入，Compare-Six 比较提交、状态与全部领域 KPI。在线与回放不变量均通过|

日志 359,113,697 字节。SHA-256 为 58de8a377ce3ee0cd099f0f92fbfaa5513d73dd1c2e67c144ef52fd48cf43e50。双方 StateHash 均为 319a3c87c1c317c23faf0d26e8febfc8d0c3b164a7848a2e33dfca3ef36d3bce。证据 six.json、comparison.json、replay/production-summary.json、terminal.json。完整回放与随机访问不同，后者另见 08。

运行中一次顺序查询读取到 #15000 时，业务从 #18942 前进至 #22996。结束时重算同一前缀的 proof 与运行时一致。
