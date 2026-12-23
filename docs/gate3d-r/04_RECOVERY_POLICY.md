# 清除与恢复

```mermaid
flowchart TD
 A[身份版本验证] -->|失败| R[拒绝]
 A -->|通过| C[仅清除所选原因]
 C --> F{Remote 且维护结束且资源可用}
 F -->|否| P[保留暂停和剩余量]
 F -->|是| E{作业 载具 验证 地点 预约一致}
 E -->|否| P
 E -->|是| V[更新版本和 due，重新调度]
```

```mermaid
flowchart LR
 EF[设备原因集合] --> B[资源许可]
 CF[作业关联腔室原因] --> B
 M[维护与模式] --> B
 B --> S[Stage]
 B --> W[Chamber work]
 B --> T[Robot transfer]
```

ReconcileWork 在故障解除、复归远程、退出维护后复核。HasRecoveryEvidence 读取 Material 与设备真实账本。暂停时按 due 减 now，二次暂停保留剩余量，旧事件版本不再匹配。载片 Abort 时 EngineeringHold 冻结机械手和预约。不得擅自送回 FOUP，交由工程核查。未实现救援机械手和通用自动处置。
