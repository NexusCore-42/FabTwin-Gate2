# 03 物理拓扑

在 Equipment 的 partial class ClusterEvidence.cs 统一 PhysicalAddress、TransferEvidence、ValidateFlight、InFlightCustody。输入为配置、真实物料、当前 CJ/PJ 清单、机器人和原始位置。取片前按当前工序推导到达阶段，在途和放片时比对已登记的到达阶段。CarrierSlot 通过载具、端口、身份、权限与原槽核验。内部地址核对设备、模块、注册及容量，指定 Chamber 和末端分别绑定。放片前和恢复前检查唯一持片、版本、预约 ID、目标、许可与门压。取片后允许来源为空。

```mermaid
flowchart LR
 F[FOUP 原槽] <--> B[大气 Buffer]
 B --> A[Aligner] --> L[单槽 Load Lock]
 L --> B
 L <--> C[指定真空 Chamber]
```

```mermaid
sequenceDiagram
 participant R as Robot
 participant E as Equipment
 participant M as Material
 R->>E: 校验阶段与许可
 E->>M: 原子取片及预约目标
 M-->>R: 末端唯一持片
 R->>E: 到期或故障恢复
 E->>M: 核对版本与目标
 M-->>E: 放片并消费预约
 E-->>R: 同批关闭门与许可
```

此矩阵仅适用当前单片串行配置。未设定所有设备必须采用该路线。
