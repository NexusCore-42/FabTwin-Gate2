# 06 故障与保管矩阵

S/results.trx 中 ClusterTests.FaultPreservesCustodyUntilVerifiedAndRestoresExactly 与 ChamberAudit 共享 VerifyWindow。每行分别使用 equipment-fault 和 chamber-fault。B 级真实内核。每个分支检查暂停、保管、环境、故障确认、原槽、预约释放与批完成，并逐字节比较两个 Journal。

|CF|µs|资源与检查|
|---|---:|---|
|01|42|大气臂取片，持片确认|
|02|84|Aligner 驻留|
|03|97|大气门搬运，目标为 LL|
|04|114|Pumping 冻结|
|05|131|真空臂向腔室搬运|
|06|158|Etch 工艺|
|07|206|真空臂回 LL|
|08|223|Venting 冻结|
|09|240|大气臂送往 Buffer|

LastBlockerResumesOnlyOnce 在 84、131、158、223 µs 注入双故障，分别覆盖两种清除次序、维护、本地控制及立即再次暂停，旧到期事件经过时不得改变保管。DurationBoundary 为 D 级负值、零和溢出测试，未将合成零时长算术等同于真实零剩余搬运故障。
