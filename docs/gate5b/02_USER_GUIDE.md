# 本机实验

1. 打开 [工作台](http://127.0.0.1:17761/live)。若服务已退出，在 D:/code/fab 使用 .NET 10 和已安装前端依赖执行下列命令。

```powershell
npm.cmd --prefix frontend run build
dotnet run -c Release --project src/FabTwin.Server -- --root D:/code/fab --port 17761
```

2. 创建「过程控制实验室」。关闭保持标称 RF，仅监测计算建议，自动会改变下一片实际输入。选择最高速度，打开「过程控制」并启动。用下拉框选晶圆，或在 SPC 点选数据，再进 FDC 查看四路 Trace 和异常区间。展开证据核对作业和冻结摘要。
3. SPC 上 UCL 是统计上限，USL 是产品规格上限。OOC 提醒过程可能偏移，OOS 才表示超规格。R2R 将本片输入与下一片请求分开。策略对比重新跑两组独立预置实验，不继承当前人工注入，等待两组结束。

![同一基线对比](../../artifacts/gate5b/browser/compare.png)
![选片与控制限](../../artifacts/gate5b/browser/spc.png)

4. 新建 FDC 故障实验室，选择自动，启动至首片量测暂停。在过程控制 → FDC 点压力异常，再恢复。第二片回槽后检查报警和 MES 暂停，复核后点解除并确认。如果仿真仍暂停，点恢复。尖峰和信号丢失也针对下一片。持续漂移会逐片累积，停止注入只停止额外漂移。

![压力异常及阻塞](../../artifacts/gate5b/browser/hold.png)

5. 若需 Host 联动，在新会话启动前进入通信，设空闲端口 19516，启动监听。从仓库根目录运行 `py -3 -B scripts/host_simulator.py --port 19516`，待建立连接后从工作台启动。首片后在 Host 输入 `status 1101 1102 1103 1104 1105 1106 1107 1108 1109 1110`。依次为温度、压力、RF、流量、最近量测、FDC、SPC、模式、已应用偏移和有效 RF。前四项来自最新采样，量测可能属于上一片。2701–2705 分别关联量测、报警、SPC、决策和应用。输入 quit 后停止监听。仅限本机实验协议子集。
