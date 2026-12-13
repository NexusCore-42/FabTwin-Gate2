# 10–13 运行时、时钟与控制网关

## 10–11 会话

Program.cs 持有按运行 ID 分隔的 LiveSession。服务驱动逐一调用 Tick，HTTP 写入与 Tick 通过同一会话锁串行化。浏览器离开不暂停仿真。SimulationSession.cs 负责输入、推进、查询和保存。观察器记录初始输入、后续输入、派工、执行及 Clock 提交，避免漏计队列峰值和统计窗口。

一次创建产生新 runId 和独立场景副本。运行中可暂停，暂停后可步进、保存和恢复。stop 结束推进，restart 创建新运行。checkpoint 将快照和事实前缀写入独立子目录，restore 校验后另开分支，源会话保留。服务重启只重新打开已归档会话及已保存的最近检查点。Saved 只接受 restore，Archived 只读。普通暂停与浏览器刷新不构成持久保存。归档前请确认不再需要修改原运行。

控制状态与业务分类分别读取 status 和 business。故障等待、人工审批、受控失败和正常完工必须分别解释。HTTP 成功表示网关接受控制，是否生产成功仍需核验提交、案例与审计。

## 12 时钟

默认演示基准为每墙钟秒推进 10 µs，realTime 为每秒 1,000,000 µs。speed 接受 0.25、0.5、1、2、5、10、25、50、100。accelerated 忽略墙钟配速，受 CPU、持久化和审计限制。actualSpeed 使用当前基准。墙钟只用于限速与统计。run-until 的 until 是绝对虚拟微秒。step 按事件推进，step-commit 停在下一提交边界，可单独观察派工。内核没有可执行工作时需查看业务分类。

## 13 网关

每个操作携带 commandId、runId、expectedVersion、payload。expectedVersion 取最新 revision，和内核 stateVersion、commitSequence、Lot 或案例 version 分开。相同已接受命令的身份与内容重发不会重复产生作用。重用 ID 更改内容会被拒绝。运行时允许旧的正版本发 pause 或 stop 以便及时制动，其余旧版本需刷新。历史视图 revision 为 -1。建会话请求本身没有幂等键，回执缓存限本进程。

每次实验保存 artifacts/gate3c/sessions/{id}/scenario.json、controls.jsonl 与 events.jsonl。前者固定初始配置，控制记录可追踪批准与拒绝，领域回放依据输入和已提交事实。审批须填写操作人、原因、当前动作、版本及 confirmed=true。本地操作人由实验者声明，不具备生产身份认证。
