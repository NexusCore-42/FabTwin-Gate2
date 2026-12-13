# R4 · 异常恢复范围

## 按已提交证据触发

```powershell
dotnet run --project src/FabTwin.Cli -- gate3b-inject scenarios/acceptance/gate3br_minimal.yaml incident.jsonl scenarios/acceptance/gate3br_chamber_rules.json
```

ProductionFaultExperiment 在 RunNext 返回后匹配事实类型、主体、可选提交号、载荷路径和值，并按匹配次数触发。规则以来源和原因坐标提交到原内核。支持设备故障及恢复、车辆健康、目的地可用性和运输恢复命令。没有匹配、超出时域或被拒绝均返回失败。规则来源标识记录操作发起方，当前没有独立身份认证。

样例对首次匹配的加工注入故障，见到暂停事实后 13 µs 提交相同原因的恢复。实测 153 次提交，完成且审计通过。FaultExperimentTests 另对照重放、恢复命令来源、唯一完成和未匹配负例。

现有入口使用 YAML 外部命令按虚拟时间注入设备和车辆故障。EapLink 按消息及业务对象身份注入通信错误。EquipmentResources 在生产模式下通过报告链路传送带故障原因、设备、腔室和状态版本的报警。报警与恢复独立于设备开始暂停或继续运行的实际时点。EAP 按对象、原因及来源版本去重。可从日志的命令、设备事实、HostReportReceived 和 Reconciliation 追查来源。

```mermaid
flowchart TD
  F[Fault command] --> P[Pause work and preserve remaining duration]
  P --> A[Alarm report sent]
  P --> R{Matching cause cleared and resources usable}
  R -->|yes| V[Resume with a new operation version]
  R -->|no| W[Retain physical work and custody]
  V --> C[Validate completion timer]
  C -->|old timer| X[Reject]
  C -->|current timer| Y[Continue job]
  T[Unresolved query] --> M[Manual disposition and hold]
```

Gate3bProductionTests 覆盖腔室中断与剩余时间续跑、旧完成定时器失效、部分加工中止和移片后拒绝。HostBoundaryTests 覆盖对账的安全和失败分支。统一操作员批准、跨系统 RecoveryCase 生命周期和注入规则计数器跨进程恢复仍待验证。
