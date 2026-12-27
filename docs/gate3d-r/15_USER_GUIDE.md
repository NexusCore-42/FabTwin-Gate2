# 操作与复验

在 D:/code/fab 使用 PowerShell 7，准备 .NET 10、Node 24、前端锁文件依赖和本机 Chromium 浏览器。先检查新端口空闲。若另有运行中服务占用 Release 文件，建议在独立源码副本构建。复制时包含当前未提交源码、frontend/public 和原 artifacts/gate3b/scenario-verification.json 测试夹具。

```powershell
npm.cmd --prefix frontend ci
pwsh -File scripts/Verify-Gate3dR.ps1 -Port 7461 -IncludeBrowser -IncludePerformance -IncludeLongRun -IncludeSix
```

验证入口自动启动独立服务，默认输出 artifacts/gate3d-r 下唯一子目录。命令失败检查 error.txt 与对应日志。summary.json 的 failed 仅反映本次执行，NOT RUN 不算通过。SkipBuild 要求已有对应版本 Release 和前端 dist。浏览器旧脚本另写 artifacts/gate3d，日志首行给出目录。脚本退出时只关闭自身服务。

手工启动已构建版本：

```powershell
dotnet src/FabTwin.Server/bin/Release/net11.0/FabTwin.Server.dll --port 7462
```

打开 http://127.0.0.1:7462/live。新建 interior，Controls 内运行至 85 µs，选择 etch-a 并打开 Tool interior。用 Inject fault 先后在 etch-a 输入原因 A、B。Incidents 中选择实例，填写处置理由并确认。先清 A，核对 B 和冻结阶段。点击提交号查看历史，返回实时。清 B，检查互锁、维护和控制模式后 Resume。正常应有 2 次加工、1 次工序结算。另用 compact 比较动作密度。不要在用户旧服务上验证新接口。
