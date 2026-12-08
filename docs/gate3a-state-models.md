# FabTwin Gate 3A 状态模型

## MCS TransportOrder

```mermaid
stateDiagram-v2
    [*] --> Requested
    Requested --> Accepted
    Accepted --> WaitingForResources
    Accepted --> Assigned
    WaitingForResources --> Assigned
    Assigned --> PickingUp
    PickingUp --> InTransit
    InTransit --> Delivering
    Delivering --> Completed
    Assigned --> RecoveryRequired
    PickingUp --> RecoveryRequired
    InTransit --> RecoveryRequired
    Delivering --> RecoveryRequired
    RecoveryRequired --> WaitingForResources: 源位改派
    RecoveryRequired --> InTransit: 实物仍在 OHT
    RecoveryRequired --> Completed: 确认已交付和释放
    WaitingForResources --> CancelRequested
    InTransit --> CancelRequested
    CancelRequested --> RecoveryRequired
    CancelRequested --> Cancelled
    RecoveryRequired --> Cancelled: 安全处置
    RecoveryRequired --> Failed: 执行提供失败证据
```

一次业务请求有稳定订单 ID。每次派车生成独立执行 ID，旧尝试保留历史。MCS 通过 `IDispatchPlanner` 读已提交的执行投影，拒绝旧执行、旧版本、过期预约和缺少实物证据的完成。零延迟下可从一个阶段直接投影到其后更靠后的已提交阶段。当前交通／超时故障主要保留恢复状态，`Failed` 为显式失败终态保留。

## AMHS TransportExecution 和 OHT

```mermaid
stateDiagram-v2
    [*] --> ToSource
    ToSource --> PickingUp: 到达源位
    PickingUp --> SourceHandshake: LoadPort 已转移保管权
    PickingUp --> ToDestination: 普通货位已取货
    SourceHandshake --> ToDestination: 交接完成
    ToDestination --> DroppingOff: 到达合法目标
    DroppingOff --> DestinationHandshake: 已交付实物
    DestinationHandshake --> Completed: 交接和预约清算
    ToSource --> RecoveryRequired
    PickingUp --> RecoveryRequired
    SourceHandshake --> RecoveryRequired
    ToDestination --> RecoveryRequired
    DroppingOff --> RecoveryRequired
    DestinationHandshake --> RecoveryRequired
    RecoveryRequired --> ToSource: 源位确认
    RecoveryRequired --> ToDestination: OHT 保管确认
    RecoveryRequired --> Completed: 目的地已确认
    ToSource --> Cancelled: 载具原位且车辆合法停靠
    RecoveryRequired --> Cancelled: 原位安全处置
    DestinationHandshake --> Cancelled: 已实物卸至替代位置
```

| 轴 | 表达 |
| --- | --- |
| Health | `Available`、`Faulted`、`Maintenance` |
| Motion | `Idle`、`Moving`、`WaitingForTraffic`、`AtPickup`、`AtDelivery`、`RecoveryRequired` |
| Load | 由 Material 载货位是否被 Carrier 占用推导 `Empty` 或 `Carrying` |
| Physical Position | 一个节点或一个轨段。轨段内保留许可，出口有容量保证。运动完成命令带车、执行与许可版本 |

## Carrier 保管权

```mermaid
flowchart LR
    A["合法源位<br/>Stocker / Buffer / LoadPort / TransferInterface"]
    B["Material 记录的 OHT 载位"]
    C["Material 记录的合法目标位"]
    A -->|"实际取货 Fact"| B
    B -->|"实际放货 Fact"| C
    B -->|"故障和等待保留同一载位"| B
    C -->|"E84 完成／恢复并释放预约"| D["已确认交付"]
```

Wafer 始终保持其直接 CarrierSlot 位置。FOUP 整体运输只变更 Carrier 保管权，业务订单和车辆位置各自有独立状态。
