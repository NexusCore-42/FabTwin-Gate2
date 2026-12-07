# FabTwin Gate 2 命令与事实

命令携带 ID、时间、相位、来源和因果标识。处理器根据已提交视图产生待提交事实、定时命令和取消请求。

| 模块 | 输入或内部命令 | 主要事实和外部观察 |
| --- | --- | --- |
| Material | 初始化种子及物料转换端口 | 初始在库物料、原子 Wafer 移动和预约、Carrier 预约／移动／释放 |
| Equipment | `equipment.configure`、`equipment.setup`、`equipment.start`、`equipment.finish` | `EquipmentConfigured`、`ChamberSetupStarted`、`ChamberSetupCompleted`、`ProcessingStarted`、`ProcessingPhaseCompleted`、`ProcessingCompleted` |
| Equipment | `equipment.fault`、`equipment.recover`、`equipment.change-control`、`equipment.change-maintenance` | `ChamberFaultRaised`、`ChamberFaultCleared`、`EquipmentFaultChanged`、`ChamberWorkPaused`、`ChamberWorkResumed`、`EquipmentControlChanged`、`EquipmentMaintenanceChanged` |
| Equipment | `equipment.begin-transfer`、`equipment.complete-transfer` | `RobotWaferTransferStarted`、`RobotWaferTransferCompleted`、`RobotWaferTransferPaused`、`RobotWaferTransferResumed` |
| AMHS / E84 | `amhs.configure`、`amhs.request`、`amhs.abort`、`amhs.recover`、内部推进和超时 | 任务预约、提取、到位、完成、进入恢复及恢复，设备端另发 `E84PortChanged` |
| E87 | `carrier.read`、`carrier.verify-id`、`carrier.verify-slots`、`carrier.access`、`carrier.port-mode` | `DeviceCarrierVerificationChanged`、端口变化与 Carrier 观察上报 |
| E90 | `substrate.locate` 及实际传片 | `DeviceWaferLocationObserved` 与带版本、历史的设备通知 |
| E40 / E94 | `job.process.create`、`job.control.create`、`job.control.start`、`job.control.abort`、`job.control.read`、`equipment.advance-job` | `DeviceJobCreated`、`DeviceJobChanged`、`DeviceJobWorkAborted` |
| EAP | `eap.configure`、`eap.send` 及内部交付、接收、上报、超时 | `HostConfigured`、`HostRequestSent`、`HostResponseReceived`、`HostRequestTimedOut`、`HostReportReceived` |
| 设备行为 | `equipment.batch.join`、`equipment.metrology.sample`、`equipment.metrology.recover`、`equipment.service` 及内部定时命令 | `FurnaceBatchChanged`、`MetrologyRunChanged`、`MeasurementRecorded`、`ChamberUsageChanged`、`ChamberServiceStarted`、`ChamberServiceCompleted` |

JSONL 表达已提交批次、调度状态和因果关系。回放将同一归约器作用于记录的事实。Host 通过通信事实投影状态，并按请求和上报 ID 去重。
