# FabTwin Gate 3A Command 与 Fact 清单

外部物流需求从场景进入 MCS。车辆健康、端点可用性及物理确认作为场景外生输入。内核分配因果关系、微秒时间和全序，不开放内部运动定时命令给 YAML。

| 阶段 | Command | 主要 Fact |
| --- | --- | --- |
| 初始化 | `material.seed`、`fleet.configure`、`equipment.configure` | Material 种子、`FleetConfigured`、`EquipmentConfigured` |
| 业务需求 | `mcs.request` | `McsOrderRequested`、`FleetTransportRequested`、`McsOrderAccepted` |
| 分车 | 内部 `fleet.assign` | `material.carrier-reserved`、`FleetTransportAssigned` |
| 进入与退出 | 内部 `fleet.enter`、`fleet.arrive` | `FleetSegmentEntered`、`FleetSegmentExited` |
| 取货与交付 | 内部 `fleet.reach`、`fleet.handoff` | `FleetHandoffStarted`、`E84PortChanged`、`FleetCarrierPickedUp`、`FleetDeliveryStarted`、`FleetCarrierDelivered`、`material.carrier-custody-transferred` |
| 成功 | 内部交接确认、`mcs.observe` | `material.carrier-reservation-released`、`FleetTransportCompleted`、`McsOrderProgressed` |
| 故障 | `fleet.health`、`fleet.endpoint`、内部 `fleet.timeout` | `FleetVehicleHealthChanged`、`FleetEndpointAvailabilityChanged`、`FleetRecoveryRequired`、设备端恢复锁 |
| 按实际保管权恢复 | `fleet.recover` | `FleetTransportResumed` 或经确认的交付／取消事实 |
| 取消与换车 | `mcs.cancel`、`mcs.reassign`、内部 `fleet.cancel-at-node` | `McsCancellationRequested`、`McsReassignmentAccepted`、`FleetCancellationRequested`、`FleetTransportCancelled`、`FleetTransportRequeued` |
| 更改目的地 | `mcs.redirect` | `McsRedirectAccepted`、`material.carrier-reservation-retargeted`、`FleetTransportRedirected` |

每个 Fact 批次包含必要的跨模块状态变化与调度动作。分车批次包括 Material 预约。实际转移和设备端状态同批提交。新目标校验失败会撤销这一批次的 E84 释放和 Material 预约更换。历史事实的先后顺序由日志保留。
