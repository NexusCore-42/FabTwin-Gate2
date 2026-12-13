# 确定性实验

派工证据 dispatch-decisions.json 中记录 fifo-v1。场景 YAML 指定 seed、规模、时域和设备链路故障。脚本参数控制重复次数和输出目录。未引入独立预热窗。Verification 模式逐提交写日志、支持快照并审计全程。批量实验复用相同持久性和审计保证。Studio 只读已导出的投影，无独立生产写入、持久化或恢复权限。

[运行指引](../testing-guide.md) 给出可执行命令。Invoke-ProductionExperiment.ps1 为每个阶段创建独立目录并记录 CLI 哈希、场景哈希、参数和性能原始值。比较每次日志 SHA-256 和六类领域报告的字节哈希。性能报告包含测量噪声，单独存放。

基准场景 gate3b_reentrant_fab.yaml，seed 928，模型 gate3b-production-v1。路由默认 BreadthFirstV1，生产派工为 FIFO。测量结果的 policyVersion 为 none，反映内核配置字段，需结合派工和路由配置解释。设置 -PauseAt 时追加独立断点实验。完整模式另调用 Verify-Gate3bIntegrated.ps1。完整生产域只验证 verification 路径，未建立可任意关闭审计的轻量模式。
