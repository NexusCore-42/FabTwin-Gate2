# 运输路由与等待

默认 BreadthFirstV1 的每条边成本为 1。TravelDurationV1 的边成本是正整数虚拟微秒。两者按轨段 ID 的序数顺序发现边，用递增序号稳定打破同成本竞争。找到更低成本时覆盖前驱，忽略队列旧条目。两种策略复用既有逐段许可与 Material 转移逻辑。

```yaml
routing:
  - policy: TravelDurationV1
```

WeightedRoutingTests 验证直接边 10 µs 与两条 1 µs 边的反例，以及逆序输入的平价路径。单批场景另做加权路线生产和回放比对。

FleetReadiness.Analyze 从有效未来命令筛选能够释放阻塞资源的事件。Delays 给出订单、持有者、资源、原因、等待时长、预计最早释放和默认 1000 µs 告警。LastProgress 使用本次等待起点。预计释放是当前计划的候选值。死锁仍需检查封闭环、容量和未来释放。告警阈值属教学参数。
