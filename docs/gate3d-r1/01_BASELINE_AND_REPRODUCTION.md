# 01 基线与复现

工作树基于 feat/fab-twin-engineering-studio-ui，HEAD 6b8f582cf826faea25eb95262fd658c023c9e0de，领先远端跟踪分支一个提交。原有 Gate 3D、3D-R 和语言文件包含未跟踪源码。原始清单、差异、隔离源及原始输出位于 artifacts/gate3d-r/r1-closure-01 下的 status.txt、before.patch、base、base-tests.log。Release 定向 LiveOperationsTests 44 通过。本文为本地复验，未改变外部 review3dr-01。

|输入|原始 HTTP 与后果|证据|
|---|---|---|
|85 µs 注入 A1，清除，注入同名 A2，以 A1 清除|clear-fault 409，equipment-recover 200，解除暂停|repeat.log|
|同样操作作用于腔室|clear-fault 409，chamber-recover 200|chamber.log|
|创建未放行批次，活动批次设备故障|85 µs 错报 PartiallyRunning，96 µs 才变为 RecoveryRequired|probe.log|
|不确认的旧恢复入口|预期拒绝，实际成功|red-api.log|

改后数据在 artifacts/gate3d-r1/rc01。对照使用新会话，不能把两个会话的故障 ID 当作相同实体。
