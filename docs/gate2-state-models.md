# FabTwin Gate 2 状态模型

| 对象 | 独立维度与约束 |
| --- | --- |
| Equipment | `Health` 由整机故障和可用腔室推导。`Control`、`Processing` 和 `Maintenance` 各自表达 |
| Chamber | `Availability`、`Setup`、`Processing`、`Fault` 分开。作业记录操作 ID、版本、结束时间和剩余时长 |
| LoadPort | 预约、预计 Carrier、方向、交接阶段、访问模式和恢复独立。物理占用和 Presence 从 Material 查询 |
| Carrier | 唯一有效物理位置。E84 预约锁定源、OHT 和目的端，释放时校验令牌和实物位置 |
| Wafer | 唯一直接位置，槽位为单容量。载具移动保留 CarrierSlot 归属。传片目标预约由 Material 维护 |

## E84

```mermaid
stateDiagram-v2
    [*] --> Reserved
    Reserved --> OnOht: 确认提取
    OnOht --> Docked: 确认交接
    Docked --> Completed: 完成并释放
    Reserved --> RecoveryRequired: 超时或中止
    OnOht --> RecoveryRequired: 超时或中止
    Docked --> RecoveryRequired: 超时或中止
    RecoveryRequired --> Reserved: 实物仍在源
    RecoveryRequired --> OnOht: 实物仍在车上
    RecoveryRequired --> Completed: 实物已到目标
```

图表达教学阶段。恢复期间保留预约与最后确认的物理占用。AMHS 与设备端通过同一事实批次确认转移。

## E87 和 E90

Carrier ID、槽图与访问许可依次确认。验证失败撤销后续许可。载具物理版本变化后旧确认失效。E90 设备历史记录经过物料确认的版本化位置，Host 经通信或查询维护视图。已经离开设备观测范围的物料由 Material 跟踪，设备查询会报告超出范围。

## E40 和 E94

| 实体 | 生命周期 |
| --- | --- |
| PJ | `Created → Queued → Running → Completed`。中止或失败分别进入 `Aborted` 或 `Failed`。`Processed` 单列已确认加工的 Wafer |
| CJ | `Queued → Running → Completed`。排队或执行时可中止，执行异常进入 `Failed` |
| JobExecution | 按 CJ 显式顺序选择 PJ 和 Wafer。准备、传入、加工、返片由对应完成事件推进 |

创建时记录材料、原槽位、配方和请求 ID。队首 CJ 具备验证条件才可启动。加工成功、Wafer 已回槽、CJ 终态和安全卸载分别校验。故障使普通加工暂停并提高版本，修复后按剩余时间续跑。失败 CJ 的加工被终止，已确认的物料位置保留。

## Batch、量测和运行状态

炉批满载或截止时检查部分批策略，运行期间各 Carrier 独立，完工原子归还材料。量测仅对实际进站且正常结束的 Wafer 产出结果。

Runner 报告 `completed`、`recoverable`、`failed`、`stopped-at-horizon` 或 `deadlocked`。终止异常优先于可恢复异常。死锁表示工作未结束且事件列表为空。
