# 02 根因及过程

1. LockEnvironment.Matches 对比 Permit 和 Transfer 两份地址。两者同错时类型与压力仍匹配，缺少独立的设备定义和工艺路线验证。
2. 对准时 Stage.Location 与 Material.Location 相等仍可能一起错到 Buffer。相等不证明工序允许该资源。
3. 旧恢复仅检查 IsPaused 为真的机械手，ReconcileWork 也只调度暂停活动。标志丢失会一起绕过预约和继续动作，允许只有清故障的草稿。

先做拓扑和阶段绑定。B/phase2.trx 从 5/10 到 8/10，仍缺暂停检查。加入暂停证据后 B/phase3.log 中合法持片也被拒，定位为 PortIsReady 要求故障设备整体可用。把端口物料身份与解除后可运行性分开。B/windows.log 中新腔室九例通过，设备路径显式传 null chamberId 被输入契约拒绝，修正为省略字段。B/matrix.log 保留测试编译错误，matrix2.log 107 项通过，multi.log 5 项通过。最终依据为 S/results.trx。
