# 51–52 启动、演示与本地复验

在项目根目录打开 PowerShell 7。使用 .NET 10 SDK、Node.js 22.18 或更新版本、npm 和可用的 Chrome。首次还原需要本地包缓存或网络。无需 Docker 或数据库。

```powershell
./scripts/Start-FabTwin.ps1
```

打开 [Live Studio](http://127.0.0.1:7319/live)。旧工作台在 [Archive](http://127.0.0.1:7319/#/workspace)。脚本复用已启动的服务。更新代码后请先保存会话，再执行 Stop-FabTwin.ps1 和 Start-FabTwin.ps1。可用 -Port 指定端口。-SkipBuild 仅用于已经构建的版本。启动日志位于 artifacts/gate3c/service。关闭网页不停止后端。

## 先观察一批自动生产

在 Live 页面选 **Single lot · automated**，点 **Create session**。调至 **0.5×**，点 **Run**。选中 foup-a，观察它从仓储位经 OHT 到 etch-a 再返库。点 **Pause**，用 **Step** 看下一事件，或用 **Commit** 看下一提交。要保留进度请在暂停时点 **Save**。关闭标签页不会停止服务，未保存运行不能跨服务重启保留。

反馈问题时，请附场景名称、会话地址、出错前的操作、虚拟时间或提交号，以及预期和实际结果。能复现时请先暂停并保存，避免重启服务丢失现场。

## 自己投片

1. 在大厅选 My first wafer lot，创建会话。记下地址栏中的运行 ID。
2. Create Lot 输入 LAB-001，选择 product-a、route-a 和 foup-a，两片。先 Create，检查 Created，再 Release。若要重复使用同名批次，另开会话。
3. 启动运行，演示时选 0.5× 或 1×。选择车辆查看载货、运输和位置，选择 etch-a 检查端口、晶圆、作业和通信。暂停后用单步检查关键提交。
4. 暂停时保存检查点。继续至完工，核对一次工序结算和两片加工。Restore 在新会话尝试另一条操作路径。原运行可归档。
5. 新建 Lost communication response。运行到 AwaitingDisposition，核对设备与 Host 的证据差异。在恢复面板填写工程师、原因，核对并确认当前允许动作，再继续运行。核查只有一次结算。
6. 历史检查时先记下提交号，完成检查后 Return to Live。若按钮不可用，先检查连接、历史模式、会话状态和当前允许的业务动作。故障及六批场景见 [场景目录](50_SCENARIO_CATALOG.md)。

## 复验与退出

```powershell
./scripts/Test-FabTwin.ps1
./scripts/Verify-Gate3c.ps1 -IncludeSix
./scripts/Stop-FabTwin.ps1
```

验收会新建多组会话并生成较大的日志，输出按随机目录保存在 artifacts/gate3c/acceptance。六批运行和回放需要预留时间及磁盘。复验脚本不会自动关闭服务。服务重启后从大厅打开归档或从最近检查点恢复。若端口冲突请改用空闲端口，先检查健康端点及日志，避免终止其他应用。
