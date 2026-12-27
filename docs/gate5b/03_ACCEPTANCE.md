# 开发验收 · 有限范围通过

> 下文为历史验收记录。当前工作树的规则、测试数及证据见[审查修复与验收](review-fixes.md)。

[原始目录](../../artifacts/gate5b/) 下的相对路径如下。本轮执行，未借用 Gate 5A 测试数。

|检查|结果|证据|
|---|---|---|
|Release 构建、后端全量|0 警告 0 错误，492 通过、0 失败、0 跳过|build-release.log、gate5b.trx、test.log|
|前端|32 通过、0 失败、0 跳过，构建成功，有大包提示|node.log、frontend.log|
|制造回归|配方 v2 完成，v3 等待处置，既有协议脚本及浏览器通过|recipes.log、gate5a.log、protocol.log|
|检查点|55、72、231 µs，覆盖加工中和待应用决策|EtchTests.RestorePreservesHistoryAndPendingInput|
|故障|压力、尖峰、缺失回槽后 Hold 和解除，漂移规则测试通过|EtchTests、browser/fdc.json|
|浏览器|三语、SPC 选片、R2R、独立对比、压力 Hold 和恢复完成|browser.log、browser/*.png|
|本机 TCP|S1F4 温度 65.057、深度 99.9461、Auto、100 W 与首片一致。2702 第二片 PressureHigh，量测 93.0067 nm，决策 Excluded|browser.log、browser/fdc.json|

[实验数据及完整哈希](acceptance.json) 对应 final/ 下各场景。25 片均有效，每片 12 点。Off 与 MonitorOnly 量测完全一致。Auto 与 Repeat 的 JSONL 逐字节一致，独立回放与在线状态哈希一致，均 491 批。所有场景不变量通过。无注入 Fdc CLI 与浏览器注入分开记录。

|指标|关闭|自动|
|---|---:|---:|
|平均深度 nm|103.004708|100.459584|
|MAE nm|3.009020|0.463896|
|RMSE nm|3.511509|0.502940|
|样本标准差 nm|1.854731|0.208494|
|OOC / OOS|20 / 5|17 / 0|
|合格率|80%|100%|
|使用非标称补偿片数 / 硬限饱和|0 / 0|24 / 0|

自动末片 88.955 W。漂移跟踪有滞后，17 次 Side8，未触发 I 越界。数值反例采用 CL=100、平均 MR=1.128，103 在界内，104 统计越界但规格内，106 超规格。未复测历史性能压力、外厂设备互操作和真实工艺校准。

复验入口为 `dotnet test FabTwin.sln -c Release -m:1`、`npm.cmd --prefix frontend test`、服务启动后 `node frontend/scripts/process.mjs 17761 artifacts/gate5b/recheck 19516`。源码以 [候选清单](../../artifacts/gate5b/candidate-manifest.json) 为准，包括未跟踪源码，排除文档与本轮生成物。按路径排序、逐文件对原始字节 SHA-256，再对路径到摘要的紧凑 JSON 映射求 SHA-256。
