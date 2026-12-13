# 62 浏览器验收

真实 Chrome 连接本机 7319，Vite 生产构建、React、Three.js 和 .NET 会话引擎一起运行。frontend/scripts/live-browser.mjs 操作页面、读取会话、检查提交、捕获控制台并截图。未使用 Mock。目录 artifacts/gate3c/browser/exact 下 1440、1920、2560 对应 1440×900、1920×1080、2560×1440，各 18 张截图和 checks.json，页面横向溢出 0，控制台 error 0。软件 WebGL 有 ReadPixels 性能提示。早期高负载 2560 测试未及时暂停，现以 0.5× 开始交互，三种尺寸已整组重新通过。

| 截图编号 | 操作与观察 |
|---|---|
| 01–04 | 首页、选场景、Live 工作区、创建 LAB-001 |
| 05–09 | 运输、设备、晶圆、槽图与作业 |
| 10–14 | 通信、注入、异常、历史与展示模式 |
| 15–18 | 生产运行、完工、归档、通信恢复 |

[运行截图](screenshots/15-running.png) · [槽图](screenshots/08-slots.png) · [恢复](screenshots/18-recovery.png)

浏览器自动化覆盖投片、暂停与单步、保存、腔室故障及恢复、历史返回、刷新、归档和通信批准。另用 live-network.mjs 断网，在暂停会话从外部推进一个提交，重连后确认收到新状态，继续完工并与 CLI 比对。旧工作台的 browser-smoke.mjs 共 42 项检查，证据见 artifacts/gate3c/browser/archive/r8-browser-verification.json。

未逐帧比对所有几何坐标，未在浏览器逐一执行所有故障组合。六批验收由真实服务 API 驱动。未验证多小时连续渲染、设备级内部动作和所有 DPI 缩放。
