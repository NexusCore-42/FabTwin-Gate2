# 11 独立复验说明

在独立工作副本使用 PowerShell 7、.NET 10 SDK、Node、可用 Chromium 和锁文件依赖。选择空闲本地端口。不要指向日常用户服务或原验收存档。

```powershell
npm.cmd --prefix frontend ci
pwsh -NoProfile -File scripts/Verify-Gate3dR.ps1 -Port 17461 -OutputDirectory artifacts/gate3d-r1/independent -IncludeBrowser -IncludeHistory -IncludeSix -IncludePerformance -IncludeLongRun
```

脚本每次创建新的结果目录，按 progress.log、summary.json、results.trx、各步骤日志和首尾 manifest 交叉复核。核验 service.json 的 PID、buildId 和 apiRevision。新机器构建 ID 可变化，先核对源码与配置，特别注意 Git 换行转换会影响原始字节摘要。自动化步骤通过不能替代人工审阅。

本次独立构建后拆分验证。17522 使用相同构建和脚本，SkipBuild 且独立运行浏览器、历史、性能和 25 片。17521 执行 LiveChecks six、Inspect-Six、CLI gate3b-replay、Compare-Six、HistoryR1 six。17523 专用于长设备标识的配置变形。附加 edge.mjs 与 long-layout3.mjs 为验收机探针，含本机路径，未编入产品。标准复验脚本覆盖主流程，补充实验可按 05、06 的步骤手工复核。

独立读者应检查两条原始反例确实先失败、合法不同槽可放行、故障 ID 与版本检查早于清除、未知结果无重工、PS-17 两批分别结算、历史 proof 对应同一会话、原槽及最后运输目标与真实账本一致。本文是复验程序及本轮自验记录，未代替外部审核人签字。
