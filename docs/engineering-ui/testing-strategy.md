# Studio 验证策略

- 内核回归使用 `dotnet test FabTwin.sln`，对照 Gate 3B 已验收版本。样本 CLI 运行与只读回放比较状态及检查点输出。
- 前端使用 Node 原生测试。测试覆盖已提交数据的出处、跨对象映射、非法 schema、缺失引用和乱序事实，以及选择与面板约束。
- 真实浏览器测试启动本地 Chrome，通过 DevTools Protocol 驱动键盘、指针和 WebGL，采集控制台、运行指标及截图。目标尺寸为 1440×900 和 1920×1080。
- 浏览器检查从真实归档进入工作台，验证分区、搜索、收藏、关联对象、域选择、路线历史、时间线和工程导航。M2 另检查 WebGL 绘制、轨道图层、相机和点击命中。
- 浏览器状态为归档只读，运行与播速相关的端到端确定性测试属于 M3。当前确定性检查比较独立重复导出，并验证浏览器交互依赖归档事实顺序。

前端构建后启动本机预览，并从另一个终端执行浏览器自动化：

```powershell
cd frontend
npm ci
npm test
npm run build
npm run preview -- --port 4183
```

```powershell
node frontend/scripts/browser-smoke.mjs --stage m2 --url http://127.0.0.1:4183/
```

归档原始日志约 408 MB。网页常规访问读取约 1.35 MB 的紧凑投影，浏览器测试不会解压该日志。
