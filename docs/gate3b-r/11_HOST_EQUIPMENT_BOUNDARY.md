# R2 · 设备与 Host 的证据边界

生产执行记录由 Equipment 持有。生产模式在 CJ 排队、开始和终止时发送带来源时间、创建和启动请求号的作业报告。原始逐片运行仍由 DeviceJobChanged 和 ProcessingCompleted 记录。EAP 在收到消息或查询响应后比较设备、对象和来源版本，保存版本对应的 MessageId、ReceivedAt 与 CorrelationId。PJ 处理记录由 CJ 观测携带。相同或旧版本不会覆盖较新结果。

```mermaid
sequenceDiagram
  participant MES
  participant EAP
  participant Equipment
  participant Material
  MES->>EAP: StartControlJob
  EAP->>Equipment: deliver
  Equipment-->>EAP: Running + response
  Equipment->>Material: transfer and return
  Equipment-->>EAP: Completed + process runs
  EAP-->>MES: received job evidence
  MES->>EAP: revoke access
```

```mermaid
stateDiagram-v2
  [*] --> PJCreated
  PJCreated --> CJQueued
  CJQueued --> CJRunning
  CJQueued --> Aborted
  CJRunning --> Aborted
  CJRunning --> Failed
  CJRunning --> Completed: all PJ wafers returned
  Completed --> HostConfirmed: report or query received
  HostConfirmed --> Settled: unload and MCS delivery
```

Gate3bDispatchResources 按不可变 Host 状态引用缓存最后一次解码。ReadJob 只接受具有匹配版本收件记录的 EAP 作业，CanUnload 依赖端口观测。E84 在物理交接时仍执行最终设备互锁。RTD 明确使用设备可用性、配方能力、机械手和腔室占用、特殊作业资源、端口及 Fleet 端点的同步调度读视图。物料交付与所需成员由 Material 核验。这些同步读视图仍有理想化假设，限制了对通信延时影响的评估。

审计器独立读取设备和 EAP 两侧，验证完成证据、运行编号和设备来源。旧归档保留无清单时的原有审计口径。新测试 HostBoundaryTests 检查生产协调代码无私有 Job Ledger 引用，并以丢失完成报告验证设备完成后仍须等待。各观测类型尚未统一质量、过期和收件元数据。设备报警独立带版本，尚未覆盖所有设备属性和重连快照。
