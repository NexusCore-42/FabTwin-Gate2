# 07 反例与证据

ClusterRecoveryEvidenceTests.cs 复用原 ChamberRecoveryTests 的真实会话和只读 EvidenceView。以下输入均为 C 级，合法对照要求有继续调度，拒绝要求明确原因、零业务事实、零调度，真实会话 checkpoint 摘要不变。B/independent-red.trx 保留原始失败和对照。最终以 S/results.trx 为准。

|范围|方法与覆盖|
|---|---|
|TP-01–06|GateAudit 及 TransferTopology，valid、foreign-source、foreign-destination、source-only、destination-only。同步改动目标时还更新预约|
|TP-07–13|missing-module、zero、capacity、robot、effector、atmosphere-chamber、vacuum-foup|
|TP-14–18|wrong-wafer、operation、missing-reservation、permit、door、pressure|
|TP-19–24|合法在途和 265 µs 原槽返回，wrong-carrier、wrong-slot、unregistered、identical|
|ST-01–08|GateAudit 及 StageInvariants，合法对准、align-buffer、lock、chamber、foreign、buffer。同步替换驻留与账本|
|ST-09–16|atmosphere、vacuum、door、reserved、stage-wafer、duplicate、unknown、slot|
|ST-17–20|合法 97、114、223 µs 及 B 级完整路线的阶段衔接|
|RC-01–09|合法转移、wrong-dwell、unpaused-only、lost-pause、missing-reservation，复合缺预约必须返回 RESERVATION_MISSING|
|RC-10–16|RecoveryConsistency，重复或错误预约、错误晶圆版本、过期转移版本、超时长、修改到期和驻留版本。负值由 SimDuration 构造器拒绝|
|RC-17–20|DurationBoundary、RecoveryR1 旧 ID / 版本，VerifyWindow 未确认清除|
|RC-21–32|双故障、重复清除、过期完成、维护与控制、空闲、其他设备故障、冲突持片、重复中断。见 06 及 S/entries.json、S/interlocks.json、S/fault-results.json|

矩阵编号与测试方法不是一一计数。过期或损坏状态通过隔离的处理器测试，不证明界面允许用户制造这些状态。
