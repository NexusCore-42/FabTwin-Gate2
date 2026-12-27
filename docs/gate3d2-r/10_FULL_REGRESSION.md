# 完整回归

S/summary.json 记录 UTC 14:32:23 至 15:04:32，退出 0。Release，SDK 10.0.401，Node 24.22.3。restore、backend、frontend、tests、node 日志和 results.trx 在 S。构建服务 PID 41560，buildId 7db13a3d-d77f-4a07-a976-e2a0aa54209b，端口 17664，已关闭。37 个入口步骤通过，另两项未运行。

|验证|结果|依据|
|---|---|---|
|后端|448/448，跳过 0|results.trx，原 374，新增 74|
|前端|28/28，跳过 0|node.log|
|专项子集|GateAudit 10，拓扑 22，驻留 15，暂停恢复 13，设备 9，腔室 9，多阻塞 4，时间 1|matrix.json|
|既有专项重跑|Chamber 87，E10 77|chamber.log、e10.log|
|浏览器|10/10|cluster、crossTool、isolation、layouts、browserAB、browserBA、interior、geometry、language、network 日志|
|制造链|全片场景、六批、三场景核对通过|full.log、long/comparison.json、R/comparison.json|
|历史|小场景通过，六批性能未运行|small/result.json、summary.json|

子集与重跑不计入独立总数。invariants.log 的 16 项观察与反例检查也不计入后端项数。
