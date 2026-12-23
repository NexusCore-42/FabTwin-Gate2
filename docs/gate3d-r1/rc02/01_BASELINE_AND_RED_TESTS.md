# 01 基线与永久反例

工作区 D:\code\fab，分支 feat/fab-twin-engineering-studio-ui，起始 HEAD 6b8f582cf826faea25eb95262fd658c023c9e0de。原工作树已有未提交实现，RC01 交付清单的 263 个文件全部与该工作树匹配。RC01 源摘要 6056f77bf7e290d9957ef46304fb2e0895bb4da5923c59ca58c5da9056b88183。原始审查目录 review3dr1-01 和 RC01 报告保留。

本组报告中证据根为 artifacts/gate3d-r1/rc02/，S 表示 suite/3b928db7c3e34da8b391864a4df350a0/。大型日志仅留在验收机。原始工作区记录见 status、before.patch、staged。先在 target 使用独立审核反例，再在隔离开发树 verification 重跑转正的 AuditChamberRecovery。两次均为 2 过 2 败，见 red.log、permanent-red.log。

复现用内部搬运场景进入 etch-a 的 ch-a 实际加工，暂停后在隔离读取视图替换物料证据并调用真实恢复处理器。valid 正常，other-chamber 安全拒绝。slot-2 与 duplicate 本应拒绝，却得到空拒绝原因及 EquipmentFaultChanged、EquipmentFaultRecorded、ChamberWorkResumed 与 equipment.finish 提案。测试截获草稿，无损坏账本写入。反例证明恢复门禁存在漏洞，不能据此断言生产历史已经发生重复加工。

复跑命令

```powershell
dotnet test FabTwin.sln -c Release -m:1 --filter FullyQualifiedName~ChamberRecoveryTests
```

修复后逐步扩展证据见 green1.log、ch.log、ch2.log、compat.log，最终以 S 下的 chamber.log 和 results.trx 为准。已保留早期探针及浏览器脚本失败记录。
