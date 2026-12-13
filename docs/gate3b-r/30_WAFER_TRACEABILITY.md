# 逐片查询

```mermaid
flowchart LR
  Seed --> CarrierSlot
  CarrierSlot --> RobotEndEffector
  RobotEndEffector --> ChamberSlot
  ChamberSlot --> RobotEndEffector
  RobotEndEffector --> CarrierSlot
  CarrierSlot -->|whole FOUP location| Custody
  ChamberSlot --> ProcessingRun --> PJ --> CJ --> Visit
```

以 foup-1-w01 为例，历史归档中的直接位置在 30、32、34、36 µs 分别由提交 135、140、145、149 更新。新六批归档对应 134、138、142、144。33 µs 均在 clean-01/ch-a。历史提交 140 已到腔室，141 才开始加工。Host 收到片位消息的时刻可以晚于直接移动。

每个晶圆的历史从 material.seeded 开始。转移校验前位置和 expectedVersion。FOUP 整体搬运只更新载具位置。查询缺少直接证据时不得补入终态。当前验收仅证明这些已归档位置类型，未覆盖任意新设备内部几何。
