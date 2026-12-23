# 运行状态

```mermaid
flowchart LR
 Clock[时钟与控制命令] --> Runtime[Running / Paused 等]
 MES[Lot 与 CurrentVisit] --> Blockers
 Tool[设备、作业和互锁] --> Blockers
 Blockers --> Business
 Fleet[队列耗尽时物流诊断] --> Business
 Runtime --> Frame
 Business --> Frame
```

运行暂停不必然阻塞生产。已关联的全部未终态 Lot 因设备停顿会报告 RecoveryRequired，即使仍有旧事件。部分阻塞且有未来事件可为 PartiallyRunning。未关联工具上的故障不直接阻塞别的设备。失败、人工处置、终态、资源等待和空队列沿用 MES 及物流判据。Frame.blockers 提供 Lot、设备、原因、动作。历史使用目标提交重算。

限制：部分运行依据尚有事件与未阻塞 Lot 推断，不证明每个 Lot 都能推进。未领取设备的需求、并存的人工案例和物流异常仍可能需要查看详细状态。
