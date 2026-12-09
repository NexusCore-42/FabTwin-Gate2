# Gate 3B 跨域生产闭环

MES 持有 Lot、路线修订和工序访问。FIFO RTD 在现有同刻调度屏障上评估已释放的访问。组合根提供设备、载具位置和运输端点的只读接口。Material、MCS、AMHS、Equipment 和 EAP 各自提交领域事实。

```mermaid
sequenceDiagram
    participant MES
    participant MCS
    participant AMHS
    participant Material
    participant EAP
    participant Equipment
    MES->>MCS: 工序访问关联的入站运输
    MCS->>AMHS: 运输需求
    AMHS->>Equipment: E84 入站交接
    AMHS->>Material: 预约及实物保管权交付
    AMHS-->>MCS: 已提交执行结果
    MCS-->>MES: 已确认交付
    MES->>EAP: 核验、许可、创建和开工作业
    EAP->>Equipment: 行为级设备请求
    Equipment->>Material: 逐片搬运并归还原槽
    Equipment-->>MES: 已提交的设备作业和加工运行证据
    MES->>EAP: 撤销访问许可
    MES->>MCS: 安全卸载及返库运输
    AMHS->>Equipment: E84 出站交接
    AMHS->>Material: 确认目标货位实物保管权
    MCS-->>MES: 已确认返库
    MES->>MES: 校验完整证据并原子结算访问
```

一个访问以其身份作为命令关联标识。两条运输腿各有稳定订单标识和用途，记录来源、目的地、实际提交的订单版本及执行标识。Gate 3B 的最小布局在每道工序结束后返回 Lot 的指定暂存货位。后续访问从该位置重新派工，最后一段标记为最终存储。

设备组合使用一个 Process Job 和一个 Control Job 执行单个访问。每次真实的逐片 Chamber 加工产生运行标识，由设备权威作业状态和 `ProcessingCompleted` 事实提供。上层访问结算要求配方、成员、作业、执行和订单关联同时成立，且所有 Wafer 和 Carrier 已确认回库。

正常流程的运输、工作和超时使用虚拟时钟。对应 Chamber 或设备故障暂停活动工作并提高定时器版本。清除联锁时现有 Equipment 恢复剩余工作，旧定时器无法完成工序。无法确认作业、交付或成员时，生产保持在等待或 Hold，实物仍由 Material 负责。

E84 出站准备和实际提货都会重新核对设备持料及当前 E87 访问。若访问许可在派车后重新授予，AMHS 启动现有恢复流程，Carrier 仍归原 LoadPort 保管。该重检使用实际交接时的设备版本和实物状态。

E84、E87、E90、E40、E94 使用仓库已有的行为级设备接口。协议合规和外部互操作属于后续里程碑。Gate 2 和 Gate 3A 继续使用各自的模型清单和历史设备故障行为。
