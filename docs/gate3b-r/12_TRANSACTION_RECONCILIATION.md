# R3 · 事务对账

内部仿真链路在 PJ 创建、CJ 创建或 CJ 启动响应超时时保留原始 TimedOut，另发一次只读查询。查询通过同一 Delay、Timeout、DuplicateMessages 机制。HostJobReconciliation 记录原请求、查询、设备、对象、决策及时间。生产访问要经过独立的完成证据与交付检查才会结算。

```mermaid
flowchart TD
  A[Original timeout] --> B[QuerySent]
  B --> C{Matching equipment and job evidence}
  C -->|missing, rejected, timeout| D[ManualDisposition]
  C -->|verified| E[Reconciled]
  E --> F{CJ completed and PJ membership matches}
  F -->|still processing| G[Wait for report]
  G --> F
  F -->|yes| H[Check material, revoke access and unload]
  F -->|failed| I[Hold]
```

基准为 scenarios/acceptance/gate3b_single_lot.yaml，Seed 928，两个作业晶圆。EapLink.dropResponseFor 选择请求，如 host/visit/5/lot-a/1/0/1/StartingJob。faults.dropQueryResponses 可使查询超时。faults.dropCompletionFor 选择 CJ。faults.completionDeadline 是从发送 Start 起算的一次性读回期限，须覆盖工艺及传输预算。过早查询只会看到 Running，后续仍需终态消息或人工调查。未设置期限且报告丢失时生产停在 Processing。faults.completionDelay 和 delayResponseFor 配合 responseDelay 可分开观察报告和响应迟到。

HostBoundaryTests 在临时目录构造场景，并逐次比较在线和重放摘要。三类响应丢失各验证一次创建和启动流程、两片加工与唯一访问结算。查询超时仍产生实际加工记录，同时保留 Held。丢失完成报告且无查询时不产生撤权或结算。有期限的完成查询可以恢复。未支持独立 Host 热重启和会话握手。配方只校验现有 RecipeId，尚无独立 Revision 证据。这些行为只适用于内部仿真协议。
