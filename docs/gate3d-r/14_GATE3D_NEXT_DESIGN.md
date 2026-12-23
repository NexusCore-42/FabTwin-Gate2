# 下一阶段候选设计，未实施

```mermaid
flowchart LR
 FOUP --> EFEM[大气机械手]
 EFEM --> Outer[外门互锁]
 Outer --> LL[压力与阀状态]
 LL --> Inner[内门互锁]
 Inner --> Vacuum[真空机械手]
 Vacuum --> PM[加工腔]
 PM --> Vacuum
 LL --> Evidence[传感器与许可记录]
 Vacuum --> Ledger[Material]
 EFEM --> Ledger
```

先明确压力单位、容差、门联锁、传感器证据、异常中间态和剩余量，随后设计可回放的运动段、空闲位置与救援责任。保持单写者与 Material 唯一权威。优先解决大日志定位与载片终止后的授权处置，再评估并行腔与双臂。此图不属于本阶段实现。
