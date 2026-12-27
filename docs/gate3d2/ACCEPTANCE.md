# Gate 3D.2 真空集群验收记录

基线 9ed4ad3。工作树实现，尚未提交。范围为一台配置启用的双臂串行集群。先读 [物理约束](CONSTRAINTS.md)。以下为开发者运行的独立路径对照，未取得外部审核人签字。

## 实现边界

- 场景 [gate3d2_cluster.yaml](../../scenarios/acceptance/gate3d2_cluster.yaml) 为 etch-a 配置一个真空臂和一个大气臂、定时 AlignerSlot、BufferSlot、单槽 LoadLockSlot。etch-b 保留旧配置。大气臂与 VTM 真空臂是独立设备资源。EFEM 和 VTM 表示固定环境的工作区域，晶圆在区域内移动时只登记在机械手末端。
- [EquipmentJobs.cs](../../src/FabTwin.Equipment/EquipmentJobs.cs) 按实际位置、工序和互锁选择机械手，依赖提交后的作业推进信号。变压前核验锁室唯一占用、预约与双门，变压完成后再提交新的搬运动作。既有 Job 版本和 Stage 到期时刻拦截旧事件。
- [LockEnvironment.cs](../../src/FabTwin.Equipment/LockEnvironment.cs) 用单个 OpenDoor 表达两侧互斥。ClusterEnvironmentChanged 携带新版本、压力、门与许可，EquipmentReducer 验证状态转换。许可关联操作、臂、晶圆、起止地址及 Material 预约。开门与取片同批，关门与放片同批。未模拟门的独立行程时间。VTM 与腔室保持真空，只有 Load Lock 离散变压。
- [EquipmentResources.cs](../../src/FabTwin.Equipment/EquipmentResources.cs) 和 [FaultPolicy.cs](../../src/FabTwin.Equipment/FaultPolicy.cs) 保留暂停时最后确认的位置与预约，标记 CustodyUnverified。持片中断后需人工核实、确认对应故障 ID，再按新版本清除。确认动作仅记录操作员决定，不能替代材料、压力和作业检查。确认失败时不移动晶圆。尚无独立现场传感器协议或自动救援。
- [ToolInterior.tsx](../../frontend/src/live/ToolInterior.tsx) 对两个基座分别求解末端姿态，共用一个锁室中心。新场景的时钟来自提交，门、压力、在途许可和保管警示读取实际帧。尺寸为示意，未验证机械碰撞。

## 复验方法

在项目根目录的 PowerShell 7 中执行，选择空闲端口。全新工作副本需先安装前端锁文件依赖。

```powershell
dotnet test FabTwin.sln -c Release -m:1
npm.cmd --prefix frontend test
npm.cmd --prefix frontend run build
pwsh -NoProfile -File scripts/Start-FabTwin.ps1 -Port 17460
node scripts/Verify-Gate3d.mjs 17460
node frontend/scripts/cluster.mjs 17460 artifacts/gate3d2/independent
```

选择 Live Studio → Vacuum cluster · EFEM / VTM → etch-a → Tool interior。可按下表的微秒时点运行至指定状态。诊断与恢复使用故障中心。完整自动入口 scripts/Verify-Gate3dR.ps1 的 IncludeBrowser 已加入 cluster 步骤。

|首片虚拟时刻（µs）|物料位置|压力|打开的门|
|---:|---|---|---|
|84|aligner|Atmosphere|无|
|97|robot-a|Atmosphere|大气侧|
|114|ll|Pumping|无|
|131|vtm-arm|Vacuum|真空侧|
|158|ch-a|Vacuum|无|
|223|ll|Venting|无|
|240|robot-a|Atmosphere|大气侧|

## 最终实测

- Release 全量 374/374，未跳过。新增 [ClusterTests.cs](../../tests/FabTwin.Tests/Integration/ClusterTests.cs) 11 项。验证错臂、错压、非法拓扑、过期许可、逐提交保管与预约、逐片归槽。42、84、97、114、131、158、206、223、240 µs 分别中断，同一断点的连续运行与恢复分支 JSONL 字节一致。持片时未经确认直接清除被拒绝。首轮测试命令前缀不符合 live/ 恢复规则，修正测试输入后通过。
- 前端 28/28。TypeScript 与 Vite 构建成功，保留 Three.js 分包超过 500 kB 提示。
- 在线与独立 CLI 两条运行路径的原始 Journal 一致。独立回放检查状态哈希、提交序号、领域指标与不变量。single 159、interior 431、cluster 475 次提交。cluster 完成 1 批、2 片、2 次加工、1 次工序，WIP 0，557 µs 完工。Journal SHA-256 为 49e0fa1185659f1b75000e9ea168a2383a93d61ad6d55433469ea97b1964ee25。
- [浏览器检查](../../frontend/scripts/cluster.mjs) 验证七个时点及 131 µs 故障、恢复两帧，逐个校验浏览器中两臂、晶圆 Mesh、门、压力、会话与提交，比较顺序回放 proof 与历史状态。正常帧通过事件流推进。初次逐帧重载页面遇到导航超时，改为同会话订阅后通过。另跑 cross-tool.mjs 通过。
- 本机证据在 artifacts/gate3d2/，含 final.log、node.log、ui.log、final-browser.log、final-browser/frames.json 及截图。最终服务 buildId 为 e1913230-3db1-4aae-bb5b-d311c6ae0649。三场景结果另存 [comparison.json](comparison.json)。

当前验收仅覆盖上述场景。未重新运行六批大日志性能矩阵，RC02-013 仍开放。多锁室并发、双臂并行调度、连续压力和实机安全认证仍需单独建模与验证。
