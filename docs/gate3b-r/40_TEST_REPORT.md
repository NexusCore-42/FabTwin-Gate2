# Gate 3B-R 测试记录

|运行|结果|证据|
|---|---|---|
|初始后端|231/231，5 分 57 秒|[基线](00_BASELINE.md)|
|初始浏览器|1440×900 旧 Play 断言失败|[失败前截图](../../artifacts/gate3b-r/browser/baseline/m2-workspace-1440x900.png)|
|阶段回归|256/256|[报告](../../artifacts/gate3b-r/verification/regression.trx)|
|首次增加断点测试|257 通过，1 失败|[文件占用失败](../../artifacts/gate3b-r/verification/final.trx)|
|修正会话释放后的 Release|258/258|[报告](../../artifacts/gate3b-r/verification/release.trx)|
|故障注入与断点|3/3|[报告](../../artifacts/gate3b-r/verification/boundaries.trx)|
|新增事实触发注入后的全量回归|259/259，零跳过，3 分 14 秒|[最终报告](../../artifacts/gate3b-r/verification/acceptance.trx)|
|前端|13/13，tsc 与 Vite 通过|[浏览器记录](34_BROWSER_VERIFICATION.md)|

首次定向测试使用自定义输出目录时 IntegrationFixture 未找到 CLI，改用标准 Release 输出后 13 项清单测试全部通过。断点测试曾在写会话未释放时读取日志，Windows 拒绝共享。将文件比较放在 Dispose 后，保留完整字节比对。测试未修改历史基准。生产构建的 WebGL 分块 571.51 kB，触发 Vite 默认体积提示。

六批正式核验见 [独立检查](41_INDEPENDENT_ACCEPTANCE.md)。报告未计入托管 CI 和外部审查。
