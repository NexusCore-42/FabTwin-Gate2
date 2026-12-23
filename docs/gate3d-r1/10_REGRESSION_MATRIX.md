# 10 回归证据

默认根目录 artifacts/gate3d-r1/rc01。构建日志位于 ../.. 下 gate3d-r/r1-closure-01/ui01-build.log 和 ui01.log。验收机 .NET SDK 10.0.401、Node v24.22.3。源码及构建摘要见 delivery-manifest.json。首轮 first-check.json 与最终清单的两端构建摘要均相同。差异限于测试工程及复验脚本，详见两份清单的 files。没有在六批运行期间改动业务代码。

|层级|检验|结果与证据|
|---|---|---|
|B/C/D|Release 全量|初轮 334/334，新增 2 项后 336/336，0 跳过，3 分 38 秒，final.trx、final.log|
|D|前端单元|28/28，无跳过，node.log|
|构建|restore、Release、前端|通过。0 个后端警告，tsc --noEmit 和 Vite 通过，Three.js 分包体积提示。Lint 未配置|
|A|故障与混合生产|entries.json、fault-results.json、production.json|
|A+C|16 项状态正例与分离副本反例|checks.json、frames.json|
|A+B|单批、内部场景与 CLI、回放|Verify-Gate3d.log，159 和 431 提交|
|B|串行和紧凑采样各 3 次|perf/measure.json，431 和 287 提交|
|B|完整 FOUP|full/production-summary.json，25 片、25 次加工、1 次访问、WIP 0|
|A|故障、恢复、物流、通信|LiveChecks.log，loaded、communication、authorized、terminated 等 JSON|
|A+D|浏览器|见 09。图像与摘要保留于本地|

A/B/C/D 代表服务、实际领域、隔离故障态及纯投影。历史故障组合中，PS 部分组合、E10 线上不可达的异常仍有验证边界，详见 03–05。
