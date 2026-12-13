# 独立核查

从原始日志和输出文件重新核验，审查脚本独立于生产 Reducer，审查人员未作外部签字。完整两次运行、重放和续跑的六份领域报告分别逐字节哈希一致。独立扫描重新计算每行哈希、全文件摘要与上一行链接，验证 30874 次提交、52000 条事实、7488 次物料转移、156 个物料对象及 72 次唯一结算。所有物料变化批的直接位置均匹配 Studio 轨迹。

- Journal SHA-256 为 58de8a377ce3ee0cd099f0f92fbfaa5513d73dd1c2e67c144ef52fd48cf43e50
- StateHash 为 319a3c87c1c317c23faf0d26e8febfc8d0c3b164a7848a2e33dfca3ef36d3bce
- CheckpointHash 为 6a2442e364974bd0559c7eb7c654b3c6c6e9e5e982c26b9dbc3a461464cefbce

完整验收使用冻结版本。后补的 gate3b-inject 是独立 CLI 实验入口，单独验证。历史与整改的报告粒度及 Host 等待路径有变化。相对历史提交数和事实数各减少 8980，最后一批完成时间由 4668 增至 4685 µs。未用新摘要替换历史验收值。

[六批结果](../../artifacts/gate3b-r/acceptance/six-lot/integrated.json) · [逐片比对](../../artifacts/gate3b-r/invariants/projection-audit.json)
