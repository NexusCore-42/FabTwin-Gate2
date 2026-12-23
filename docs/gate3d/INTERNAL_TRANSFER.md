# Gate 3D 设备内部制造与复验

## 操作

执行 `./scripts/Start-FabTwin.ps1` 后进入 [Live Studio](http://127.0.0.1:7319/live)，选择 EFEM · Load lock · Etch。创建会话，选择 etch-a，打开 Tool interior。建议 0.5× 或 1×。用 Controls 中的指定时刻运行检查中间帧。选晶圆查看 Material 的唯一位置，选设备查看物理状态与 Host 观察。暂停后保存检查点，可恢复至独立会话。

新场景为 scenarios/acceptance/gate3d_internal_transfer.yaml。原有未声明 stageDuration 的模块保留被动位置语义，单批直送场景的原始日志哈希与 3C.1 基准一致。

## 行为与证据

```mermaid
flowchart LR
  A[FOUP 原槽] --> B[BufferIn]
  B --> C[Load Lock PumpDown]
  C --> D[Stabilize / Etch / Purge]
  D --> E[Load Lock Vent]
  E --> F[BufferOut]
  F --> A
```

每条边表示一次实际的 BeginTransfer 和 CompleteTransfer。Material 在取片时将晶圆移到机械手并预留目标，放片时消耗预约。机械手和 Material 在同一事实批次更新。腔室只有在加工结束后计入 Processed，归还原槽后才处理下一片。

- 在 EquipmentJobs 内复用 AdvanceJob、JobExecution 及其版本。配置要求一个有正停留时间的 Buffer 和一个有正循环时间的单槽 Load Lock。先选最低可用缓存槽。每次内站等待检查晶圆、模块、容量及当前作业版本。单设备串行，资源条件被破坏时安全失败，不越过缺失物料证据。
- 机械手单次轨迹由配置的传送时间划分为至多 20 段。RobotTransferProgress 更新剩余时间，使用原仿真队列，显示刷新不触发运动。按原操作 ID、版本、到期时刻过滤故障前的旧采样。故障暂停保留晶圆和预约。恢复沿用剩余时间。内部阶段及腔室同样按剩余时间恢复。
- ToolInterior 使用已提交晶圆位置、源和目标、时钟、作业阶段及配方。历史旧日志从同批 Material 移动事实提取取片位置。采样场景以提交时间计算关节姿态。旧版无采样传送及阶段进度条允许在有效时间区间内按显示倍率插值。断线、历史、暂停及故障时停止插值。画面不能确认加工或物料交接。
- kinematics.ts 使用双连杆平面逆运动学、腕部方向补偿及 Z 轴升降。通过五次平滑曲线依次抬片、缩臂、旋转变高、伸臂、放片。连杆长 1.56 和 1.50，末端偏置 1.02，300 mm 晶圆直径对应 1.20 场景单位。几何为工程示例。机构尺寸未按厂商实机校准。
- 腔室阶段来自 ChamberWork.PhaseIndex 与配方，紫色加工区表示 Etch 活动。Load Lock 环形标记表示抽气或放气的阶段进度，不代表实测压力。Buffer 显示实际槽位与容量。物料清单或预约本身不会绘制额外晶圆。

## 验收证据

| 虚拟时间 µs | 浏览器检查 |
|---|---|
| 42 | 第 1 片在 robot-a，进度 40% |
| 56 | buf 入站停留 |
| 85 | ll 抽气 |
| 120 / 140 / 165 | ch-a 稳定、刻蚀和吹扫 |
| 196 | ll 放气 |
| 230 | buf 出站停留 |
| 260 | 第 1 片归槽，第 2 片在机械手 |

[浏览器实测](../../artifacts/gate3d/b500ed55-867f-49f4-b12a-fb4b8eb2d36c/checks.json) · [搬运](../../artifacts/gate3d/b500ed55-867f-49f4-b12a-fb4b8eb2d36c/42-Transferring.png) · [加工](../../artifacts/gate3d/b500ed55-867f-49f4-b12a-fb4b8eb2d36c/140-Etch.png) · [历史回看](../../artifacts/gate3d/ad500c16-eba4-438a-b981-b1c32d8e4bbb/history.png)

[确定性对照](../../artifacts/gate3d/verify-5b31c0ef-b935-4dc1-874a-1e2f92ea39fd/comparison.json) 中，单批直送 159 次提交。内部路线 431 次提交，包括 12 次传送产生的 228 次轨迹采样。509 µs 完工，1 批、2 片、2 次加工、1 次工序结算，WIP 为 0。两个场景分别核对 CLI 和在线原始日志，独立回放核对终态哈希、提交数、全部领域指标及不变量。浏览器指定时刻停止会增加 Clock 提交，单独验收。

专项测试检查每次放片及采样的 Material 位置。42、56、85、130、196 µs 分别在在途、缓存、抽气、加工和放气期间注入设备故障，延后 40 µs 再恢复，断点与连续运行的日志逐字节相同。前端测试覆盖正逆解、不可达目标、暂停、跨角度边界、空槽和预约误显示。

```powershell
dotnet test FabTwin.sln -m:1
npm.cmd --prefix frontend test
./scripts/Start-FabTwin.ps1
node scripts/Verify-Gate3d.mjs 7319
node frontend/scripts/gate3d.mjs 7319
node frontend/scripts/tool-interior.mjs 7319
```

## 边界

本次为单臂串行行为模型。未建模独立真空侧机械手、空臂回程轨迹、关节限速与碰撞验证、阀门及双门互锁、气压连续变化、等离子体与刻蚀深度。无搬运任务时机械臂为示意停放位。Load Lock 和 Buffer 由设备内部路线驱动，不承担厂级物流。缺少以上模型时不能据图推断实机安全间距、门位或工艺参数。
