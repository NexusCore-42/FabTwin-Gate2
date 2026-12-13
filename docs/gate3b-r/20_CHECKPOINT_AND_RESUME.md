# 生产域暂停、恢复与重放

IProductionSession 对外提供 RunNext、RunUntil、QueryState、Save 和 Resume。ProductionSessions.Create 建立一次新实验，Restore 读取已有快照。重放只应用记录，续跑会消费待执行队列，重新开始需要新日志。未提供改变场景后从旧快照分叉的能力。

```mermaid
stateDiagram-v2
 [*] --> Created
 Created --> Paused: RunNext or RunUntil
 Paused --> Saved: Save
 Saved --> Restored: Restore
 Restored --> Completed: Resume
 Created --> Completed: Resume
```

```mermaid
flowchart LR
 Snapshot --> Match
 Journal --> PrefixReplay
 PrefixReplay --> Match
 Scenario --> Match
 Match -->|manifest position and checkpoint agree| OpenForAppend
 Match -->|conflict or torn tail| Reject
 OpenForAppend --> Run
 Run --> Audit
```

Restore 检查日志尾部、清单、快照版本和位置。前缀重放重建诊断并核对快照哈希。重新打开写入时再次验证位置。该方案需保留完整前缀，恢复成本随前缀长度增长。

ProductionCheckpointTests 在投片、派工、E84、轨段、取货、作业、机械手和加工边界保存日志副本，逐个恢复并比较最终字节和检查点。负例包括损坏快照、版本不符、不同场景、截断尾部及已追加的日志。六批恢复点为 33 µs，提交 140，已执行 90 个事件，待执行 1 项。见 [暂停记录](../../artifacts/gate3b-r/acceptance/six-lot/resume/pause.json)。
