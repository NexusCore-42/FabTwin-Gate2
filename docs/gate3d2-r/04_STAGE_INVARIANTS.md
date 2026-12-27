# 04 驻留约束

```mermaid
flowchart LR
 Load --> BufferIn[BufferIn · Buffer] --> Align[Align · Aligner] --> Pump[PumpDown · LL]
 Pump --> Ready[VacuumReady · LL] --> Process[指定 Chamber] --> Vent[Vent · LL]
 Vent --> Air[AtmosphereReady · LL] --> Out[BufferOut · Buffer] --> Next[NextWafer · 原槽]
```

```mermaid
stateDiagram-v2
 Atmosphere --> Pumping: LL 持片且关门
 Pumping --> Vacuum: 版本及到期核对
 Vacuum --> Venting: LL 持片且关门
 Venting --> Atmosphere: 版本及到期核对
```

EquipmentJobs.PlanJobStep 先确定任务与物料。只有已提交的 InternalStage 才代表驻留。搬运开始即预写将到达的 Phase，故 PumpDown 加 Transfer 并不代表已经抽气。StageEvidence 对起始、到期与恢复核对 Kind、登记、模块、数量、工时、当前晶圆、排他预约和门压。变压开始检查前置压力，驻留检查过渡态。无 Stage 的加工仍使用指定腔室和 ChamberEvidence。
