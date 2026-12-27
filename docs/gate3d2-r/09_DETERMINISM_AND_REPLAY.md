# 确定性与回放

S/replay.log 和 R/comparison.json 对比服务运行、CLI 独立生成和读取事实的回放。生成的 JSONL 直接做 SHA-256，未重排。核对提交序号、StateHash、审计和指标。三项均与 docs/gate3d2/comparison.json 的对应日志和状态摘要相同。完整哈希见 acceptance-summary.json。

|场景|提交序号|末批完成 µs|日志 SHA-256 前缀|
|---|---:|---:|---|
|single|159|99|1406184095d0|
|interior|431|509|61c64a367001|
|cluster|475|557|49e0fa118565|

S/results.trx 的 18 个故障窗口对比断点分支和连续分支的 Journal。S/cluster/frames.json 与 cluster.log 记录 7 个时间点和故障、恢复两帧。每次重建验证 proof、状态和当前修订。S/small/result.json 的 43 次查询等价且隔离，P50 11.72 ms，P95 24.42 ms，最大 41.38 ms。未对六批深历史作性能推断。

补验会话 353b8c0b711549b7abbefc8ee4a30eb8，原始 artifacts/gate3d2-r/terminal-session.json，摘要 cluster-terminal.json。1500 µs 排空时 475 次提交，状态哈希与 R 相同。全账本三片均处于互异载具槽，本批两片回到 foup-a 的 5、7。机械手无在途、ch-a 空闲、两门关闭、大气、无许可或物料预约。
