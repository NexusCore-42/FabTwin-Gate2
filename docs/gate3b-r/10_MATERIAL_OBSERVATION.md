# 独立载具清单与观测

MesModule.Admit 在创建生产批时冻结 CarrierManifest。显式 expectedSlots 依 YAML 中 wafers 原始顺序配对，再按槽号排列。缺省从尚未发运的初始位置冻结 AdmissionSnapshot。版本 1 清单绑定 Lot、Carrier、登记时间和关联 ID。当前只支持固定成员及整盒返库。复用清单前检查有效性和所属对象。

```yaml
    wafers: ["wafer-a", "wafer-a-second"]
    expectedSlots: [5, 7]
```

设备在 VerifySlots 时观测实际槽位。LoadPortDefinition.sensor 可以配置 quality、reportedId、reportedSlots 和 identifyWafers。默认只比较槽集合。显式启用身份识别后还会拒绝身份互换。Host 的成员核验仍使用现有谱系。物料守恒约束在入批时已要求成员吻合，真实缺片可能先被拒绝入批。

```mermaid
flowchart LR
  YAML --> Manifest
  AdmissionSnapshot --> Manifest
  Manifest --> VerifySlotMap
  Material --> Mapper
  SensorFault --> Mapper
  Mapper --> VerifySlotMap
  VerifySlotMap -->|match| Access
  VerifySlotMap -->|mismatch| Hold
```

ManifestObservationTests 运行 13 项。显式清单 5、7 与实际 5、11 的实验在 DeviceCarrierVerificationChanged 中记录预期和实测，未授权访问、未建单、无 ProcessingStarted。注入传感偏差时，核验事实存放模拟读数，原始端口查询仍保留物理槽图。需统一两种读数的展示与来源标识。

```mermaid
flowchart LR
 Stocker -->|pick| OHT
 OHT -->|E84 delivery| LoadPort
 LoadPort -->|after access revoked| OHT
 OHT -->|return| Stocker
```
