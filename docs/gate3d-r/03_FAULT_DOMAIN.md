# 故障领域

生产模式使用 EquipmentFaultRecorded。fault/ 加已记录的 CommandId 标识一次发生。设备、可选腔室、cause 共同限制同一活动原因。解除后再发生产生新身份。FaultHistory 由 reducer 投影，Faults 仍承担互锁。记录操作者、仿真时刻、控制作业、涉及晶圆和关联号。Ack 不解锁，版本递增。清除时原 Ack 原因仍可在先前 Fact 查到。未迁移存量缺历史的旧日志。

```mermaid
stateDiagram-v2
 [*] --> Active
 Active --> Acknowledged: ack-fault
 Active --> Cleared: clear-fault
 Acknowledged --> Cleared: clear-fault
 Cleared --> [*]
```

HTTP 使用 runId、expectedVersion、commandId，处置 payload 提供 operator、reason、confirmed、equipmentId、faultId、version。旧单原因接口仍可使用。请求去重限现有会话。故障仅为仿真行为，未增加 SEMI 映射。
