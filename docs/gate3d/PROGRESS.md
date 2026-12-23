# Gate 3D 启动与前置闸门

本轮授权启动精细化设备数字孪生。既有 Gate 3C.1 Simulation Runtime 为强制前置验收。Gate 3C 其余未决项沿用 ../gate3c/63_INDEPENDENT_ACCEPTANCE.md，不能用单批运行结果替代整阶段验收。

## 验收顺序

1. 先构建当前服务与 Studio，核实运行身份和控制边界。以 CLI 单批为基准，对照演示 1×、10×、加速、暂停继续、检查点分支和浏览器断线续跑的原始日志、状态与领域 KPI。
2. 通过后启动 Gate 3D 首个增量，按设备查看 EFEM、Load Port、Robot、Chamber 和晶圆所在位置。接入既有实时与历史帧，沿用对象选择和检查器。
3. 后续逐步核验模块尺寸与运动学、取放路径、互锁及故障停驻。缺少物理证据时只提供示意，不能自行生成搬运事实。

## Gate 3C.1 运行时专项验收

PASS，范围为现有单批运行时和故障控制用例。基线 6b8f582，使用当前工作树的多语言 Studio。服务从 scripts/Start-FabTwin.ps1 启动。执行 scripts/LiveChecks.mjs、frontend/scripts/live-network.mjs 和 scripts/Compare-LiveEvidence.mjs。

- 单批七种运行方式均为 159 个提交，原始日志 SHA-256、终态哈希、领域指标及审计一致。4 µs 精确停时、历史只读、增量合并、重复与过期命令、检查点分支均通过。设备和载货 OHT 故障可恢复。部分中止经批准后受控失败。
- 首次浏览器在等待暂停时超时，该会话只记录到启动请求。原脚本重跑通过，离线期间推进 37 → 38，约 1.91 秒完成重连。首次原因尚未定位，保留为交互稳定性风险。
- [运行比对](../../artifacts/gate3d/preflight-d81e946e59444a06b610e162b8e24882/comparison.json) · [浏览器重试](../../artifacts/gate3d/preflight-d81e946e59444a06b610e162b8e24882/retry/browser.json)
- 本次未重跑六批和后端全套测试。Gate 3C 总评仍为 PARTIAL PASS。

## Gate 3D 首个增量

在 /live 进入 Equipment breakdown，运行至暂停。选择 etch-a 并点击 Tool interior。视图以 Material 的 CarrierSlot、RobotEndEffector 和 ChamberSlot 确定物料，设备状态解释搬运和故障。点击模块或晶圆联动 Inspector。使用提交历史回看，Fab 3D 返回全厂。

前端 24 项测试通过，Vite 构建成功，Three.js 分块约 523 kB 有体积警告。node frontend/scripts/tool-interior.mjs 7319 在 1440×900 下检查了提交 94 的腔室故障及两片晶圆位置，回看提交 14 时设备内无晶圆，实时提交号未变。控制台无错误。

[故障截图](../../artifacts/gate3d/7839e9ab-d18b-425a-94ef-729445773e50/fault.png) · [历史截图](../../artifacts/gate3d/7839e9ab-d18b-425a-94ef-729445773e50/history.png)

以上为首个增量的历史记录。后续设备内部路线和运动学复验见下节。

## Gate 3D 逐片搬运与分段加工

单臂串行场景验收通过。入口为 [设备内部制造与复验](INTERNAL_TRANSFER.md)。原有场景维持直送，新增 interior 使用仿真轨迹采样、双连杆逆解、实际 Buffer 和 Load Lock 槽位以及三段配方。多机械手、空臂回程、门阀与连续压力模型仍未覆盖。

- 后端 [motion.trx](../../artifacts/gate3d/motion.trx) 共 311 项，0 失败，0 跳过，7 分 29 秒。包含 6 项新增设备内部测试。
- 前端 [node.log](../../artifacts/gate3d/node.log) 共 27 项，0 失败，0 跳过。首次测试暴露旧投影字段不完整时的读取错误，补充可选字段保护后通过。生产构建成功，Three.js 分块约 523 kB，有体积提示。
- 两次浏览器实验分别覆盖新路线 9 个时点、暂停与恢复，以及原故障和历史回看。CLI、服务、独立回放验证两条路线。
- 前一次全量回归占用 Debug DLL 时，专项编译发生文件锁冲突。改为单独的项目配置验证专项测试，待原进程结束后再次执行完整解决方案回归。未跳过失败用例。
- 本次未提交或推送。保留原工作区的多语言改动。
