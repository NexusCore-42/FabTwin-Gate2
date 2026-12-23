# 内部传输

```mermaid
sequenceDiagram
 participant J as JobExecution
 participant E as Equipment
 participant L as Material
 J->>E: 申请下一段
 E->>L: 核验源点、版本、末端与目标
 L-->>E: 原子移动至末端并预约目的地
 E->>E: 排程样本和完成事件
 alt 互锁或终止
 E->>E: 暂停，旧版本失效
 else 完成且证据有效
 E->>L: 放片并解除预约
 end
```

```mermaid
flowchart LR
 Journal --> Inspect[复核前缀与重建审计]
 Snapshot --> Restore[恢复状态与事件队列]
 Inspect --> Fork[新会话]
 Restore --> Fork
 Fork --> Check[原预约、剩余量与版本校验]
 Check -->|允许| Resume
 Check -->|阻塞| Hold
```

内部示例按 FOUP、Buffer、Load Lock、Chamber、Load Lock、Buffer、FOUP 路径逐片运行。Chamber 配方分段。Stage 非独立物料账本。旧样本和完成事件不得结算新操作。LiveOperationsTests.InternalFaultFreezesCustodyAndRestoresExactly 在 42、54、56、85、120、130、165、196、230、240 µs 注入，超过旧动作时限再恢复，逐字节比较分支与连续日志。测试检查故障位置，不能仅凭注入时间证明每个阶段名称，需对照真实轨迹。
