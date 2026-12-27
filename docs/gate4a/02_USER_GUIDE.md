# 在 FabTwin 中运行一次调度实验

## 1　打开 Live Studio

在已经安装前端依赖的本机使用 PowerShell 7。当前工作树自带本地隔离 SDK 时可直接使用下列命令。

```powershell
Set-Location D:\code\fab
$local="$PWD\artifacts\gate3d2-r\sdk"
if (Test-Path "$local\dotnet.exe") { $env:Path="$local;$env:Path" }
pwsh -NoProfile -File scripts/Start-FabTwin.ps1 -Port 7319
Start-Process 'http://127.0.0.1:7319/live'
```

已有验收服务运行期间可直接打开 [Live Studio](http://127.0.0.1:17671/live)。使用页面右上角的语言菜单切换简体中文、English 或日本語。

## 2　看第一轮竞争

选择 **调度实验室 / Scheduling Lab**，策略选 FIFO，创建会话。启动后打开顶栏的 **生产调度**。约 7 µs 时暂停，点 WIP 的 lot-c。查看载具位置、工序、等待时间和候选设备。两台设备此时通常已分配给 lot-a、lot-b。

![在制品与候选](../../artifacts/gate4a/wip.png)

在 **派工决策** 中选取时间和访问编号。已选中表示已经承诺。排序靠后表示该候选合法，但在当前规则下落后。设备已被承诺等原因表示不具备资格。切换 **设备** 查看候选队列、加工和换型区间。点设备旁的 3D 按钮定位，也可以用顶部 3D 返回，不会创建新会话。

## 3　观察换型和超时

在新的 FIFO 实验或尚未越过目标时点的会话中，打开控制面板，输入绝对时间，点击运行至该时刻。

|时点|查看位置|观察内容|
|---|---|---|
|70 µs|设备|两台设备正在准备配方，准备结束后才加工|
|245 µs|CQT|首批时间窗达到琥珀色预警|
|310 µs|CQT|出现红色违规。示例使用 Warn，仍可继续|
|运行完成|KPI|末批完成时间、平均周期、排队、换型、利用率|

![时间窗](../../artifacts/gate4a/warning.png)

切换到 Max 并恢复可加快执行。时间显示可能到 5000 µs，这是场景上限。KPI 的 Makespan 使用最后一批的实际完成时间。

## 4　比较两种策略

打开 **策略对比**，选择 FIFO 和 FAB_BALANCED，点击对比并等待两个独立实验结束。查看左侧 B−A 和右侧实际顺序，点击策略链接可打开独立会话。更改策略后需重新运行。比较使用当前场景的预置初始条件，不复制手工故障。

![策略对比](../../artifacts/gate4a/compare.png)

## 5　观察晶圆组批

返回会话列表，选择 **多产品混合生产 / Fab Production Mix**，选 SPT，创建后使用 Max 运行。进入生产调度的 **组批** 页，核对 FOUP、晶圆 ID、数量、下限和等待时间。查看设备加工行，展开多片批次可读运行 ID。该示例中 2 或 3 片可直接组成一批，1 片需要等待至少 55 µs。点 3D 回到原场景。

![晶圆组批](../../artifacts/gate4a/batch.png)

图像位于本机 artifacts/gate4a。独立机器可以运行 frontend/scripts/scheduling.mjs 重新生成。
