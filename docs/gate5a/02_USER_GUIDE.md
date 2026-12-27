# Protocol Lab 操作指南

## 启动

Windows 使用 PowerShell 7、.NET 10 SDK、Node/npm、Python 3.10+ 和 py 启动器。脚本优先使用本仓库原有隔离 SDK。首次还原依赖需要网络。请在仓库根目录执行。

```powershell
pwsh -NoProfile -File scripts/Start-ProtocolLab.ps1 -WithHost
```

默认 HTTP 7319、HSMS 5000。若冲突，追加 `-HttpPort 17319 -HsmsPort 15000`。启动器创建独立 Protocol Lab 会话并开启监听，打印带会话 ID 的 URL 和仅针对本次进程的停止命令。打开该 URL，点击顶部「通信」。不要重复创建会话或监听同一端口。

已有 Studio 服务也可打开 /live，选择「协议实验室」→「创建会话」→「通信」，选择空闲端口，点「开始监听」。在另一终端启动 Host，端口应和页面一致。

```powershell
pwsh -NoProfile -File scripts/Start-HostSimulator.ps1 -HsmsPort 5000
```

Host 自动 Select、Linktest、S1F13 和 S1F17。监控应显示 Selected、Communicating 和 OnlineRemote。Host 提示符中逐条输入，第一条可检查连接和设备状态。

```text
status 1001 1003 1004 1013
id
list
get ETCH-R1@2
```

## 两片晶圆操作

1. 点 Studio「运行」。到首片开始加工时，实验自动在 36 µs 停住仿真时钟。此时设备仍处于 Processing，Host 可继续通信。搜索 2301，点击 S6F11 查看真实 PJ、CJ、晶圆和配方。点击对应 S6F12 核查应答。原始字节可展开复制。
2. 在 Host 输入 `pause`。用 `status 1004 1009 1013` 查看 Paused 与 wafer-a。再次暂停应拒绝。可在 Studio 单步一次，再输入 `resume`，设备恢复剩余加工时间。Host 的 resume 与 Studio 的「继续」分别控制设备和实验时钟。
3. 测试故障前保持实验时钟暂停，设备状态应为 Processing。点「设备故障」并确认。Host 自动回复 S5F2，查询 `status 1004 1012` 仍是 Fault 和 1。Host 输入 `resume` 应被拒绝。在工作台依次「确认故障」「清除故障」，查看第二条 S5F1 的解除码 05。
4. 输入 `reconnect`，再查 `status 1004 1006 1009`。重连不会重新下发作业。输入 `offline` 后不允许远程控制，输入 `online` 可重新申请。Local / Remote 请在开工前切换，运行中的设备互锁可能拒绝 Local。
5. 点「3D」查看设备，再点「通信」返回。点「继续」到第二片，确认 wafer-a-second 后再点「继续」直到 Completed。查询 `status 1011` 应为 2。点击报文详情的关联提交可检查当时的制造状态；返回实时后再打开通信。历史不会重发。
6. Host 输入 `quit`，页面点「停止监听」。若要停整个服务，执行启动器打印的 Stop 命令。手工启动的 Studio 使用原有停止方式。停止监听不终止制造。

![加工事件和应答](../../artifacts/gate5a/protocol/monitor.png)

![故障上报与确认](../../artifacts/gate5a/protocol/alarm.png)

![切换到现场三维视图](../../artifacts/gate5a/protocol/tool.png)

## 接入其他 Host

先退出内置 Host。设置 Active、127.0.0.1、页面端口、Session ID 1。Select 后发 S1F13 W 空列表、S1F17 W 无体，再发 S1F3 W 的 U4 列表。允许设备主动上报，在等待请求回复期间也要及时回应 S6F11 与 S5F1。详见[协议配置](01_PROTOCOL_INTERFACE.md)。仅供本机仿真，禁止连接真实生产设备。
