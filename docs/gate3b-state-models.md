# Gate 3B 状态模型

## Lot 与 OperationVisit

```mermaid
stateDiagram-v2
    [*] --> Created: 准入
    Created --> Released: 虚拟投片时点
    Released --> WaitingDispatch: 创建首访问
    WaitingDispatch --> InProduction: 提交派工
    InProduction --> WaitingDispatch: 结算并等待下一访问
    InProduction --> Completed: 末访和返库证据
    WaitingDispatch --> Held: 暂停生产
    InProduction --> Held: 暂停或证据失败
    Held --> WaitingDispatch: 恢复此前可派工状态
    Held --> Cancelled: 确认安全在库
```

用户 Hold 保存原阶段。若证据失败触发安全 Hold，访问冻结并保留原因和实物状态。无可用恢复证据时保持等待人工处置。已开始的物理动作仍然遵守原有交接和设备联锁。

```mermaid
flowchart LR
    Ready --> Claimed --> AwaitingInbound --> Arrived
    Arrived --> VerifyingIdentity --> VerifyingSlots --> EnablingAccess
    EnablingAccess --> CreatingProcessJob --> CreatingControlJob --> StartingJob
    StartingJob --> Processing --> RevokingAccess --> ReadyToUnload
    ReadyToUnload --> AwaitingOutbound --> Completed
    AwaitingInbound --> Held
    VerifyingSlots --> Held
    Processing --> Held
    AwaitingOutbound --> Held
```

访问主键绑定 Lot、路线修订、工序序号和访问尝试。同一设备组在不同工序可重复出现。下一工序在新调度提案中读取前序的已提交结算。末访的完成与 Lot 的终态处在同一个事实批次。

## 运输关系

| 实体 | 关联 | 迁移条件 |
| --- | --- | --- |
| 入站运输腿 | Visit、Carrier、稳定业务订单编号、实际执行和订单版本 | MCS、AMHS 已交付并清算预约，Material 确认所选 LoadPort |
| 设备作业 | Visit、设备、端口、PJ、CJ、配方和加工运行 | EAP 事务逐项确认核验。完工由 Equipment 作业与逐片运行确定 |
| 出站运输腿 | 同一 Visit、不同业务订单编号、目标货位 | 已解除 E87 访问与设备持料，E84 完成卸载，实物在配置货位 |

Fact 提交后只有 Material 中有权威实物位置。MES 持有每条腿的计划和交付证据，EAP 投影按原有版本规则更新。
