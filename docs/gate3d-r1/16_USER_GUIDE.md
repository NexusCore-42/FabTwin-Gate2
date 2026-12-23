# 16 独立复验

在已安装 .NET 10、Node、前端锁定依赖及 Chromium 浏览器的独立工作副本根目录使用 PowerShell 7。不要指向用户现有服务。

```powershell
pwsh -NoProfile -File scripts/Verify-Gate3dR.ps1 -Port 7477 -OutputDirectory artifacts/gate3d-r1 -IncludeBrowser -IncludeHistory -IncludeSix -IncludePerformance -IncludeLongRun
```

每次创建新目录。历史小样依赖 RecoveryR1 生成的 run；六批深度查询需同时指定 IncludeSix 和 IncludeHistory。SkipBuild 只适用于已验证的 Release 和 dist。服务先核验版本和 PID，只终止自身进程。查看 progress.log、summary.json 和每项日志。子步骤失败会返回非零，未请求的项目为 NOT RUN，进程冲突为 BLOCKED。脚本成功不构成阶段准入。

在 /live 选择 interior。运行至 85 µs，注入设备故障，Fault Center 中按实例填写操作者、原因并显式确认。确认后使用新版本清除；存在其他故障时保持暂停。历史检查期间禁止写入，返回实时后重新检查实例。3D 按钮切换场景挂载。保存检查点或归档后再关闭服务；普通完成态不保证重启可见。

本地证据目录不纳入 Git。运行中请勿移动会话或手工编辑 events.jsonl。失效缓存会被丢弃，无法核验时保留原始日志并调查。
