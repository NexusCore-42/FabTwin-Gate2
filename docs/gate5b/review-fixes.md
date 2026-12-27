# FabTwin 审查修复与验收

基线 e933cea54dabda10ad69308c14436e0caeb876e3，另含未提交修改。以本机[新证据目录](../../artifacts/gate5b/review-fixes/final/)中的 regression.trx 和各脚本日志核对业务验收。原 541 文件清单保留供追溯，W1-01 更新后的[候选清单](../../artifacts/gate5b/review-fixes/w1-01/candidate-manifest.json)包含归档测试输入。旧 acceptance.json、早期的 492/32 和后续的 33 来自不同验收记录，无法用今天的工作树反推旧散列。本次不改写历史产物。

## 复核清单

|FT-AUD|处理与验证范围|
|---|---|
|001|末道完成只结算 Visit，人工 Hold 保留到版本有效的显式放行，避免重复结算。|
|002|人工 Hold 期间仍检查 CQT，到期转 CQT_EXPIRED，禁止普通解锁。未补造历史告警。|
|003|在压力切换完成、机械手未接手的边界暂停并保留现场。恢复校验环境、门、预约、片位和版本后重新安排推进。ClusterTests 覆盖 123、124、125 µs。|
|004|选用阻塞策略时严重异常末片也须安全回槽并人工放行后才关闭作业。只通知模式不变。ReviewRegressionTests 覆盖越界与缺测。|
|005–006|2705 区分 Applied 与 Retained。新增 1111–1116 标明样本与量测各自来源，详见使用指南。process.mjs 验证沿用事件及量测变量。|
|007|调度生产统计截到完成时刻，保存该时点设备计数。六批场景 702 µs，场景结束 5000 µs。物流另有统计窗口。|
|008|内核消费后拒绝的命令保存拒绝回执，刷新版本不能把原 ID 变成成功。|
|009–010|非 fleet 校验车辆和初始占用。Gate 2 先检查外部命令权限，再检查非空对象与主要命令类型。未穷举所有嵌套业务参数。|
|011|普通回放拒绝截断尾行。保留显式断点恢复完整前缀的能力。见 RunnerTests。|
|012|CLI 转换事件，MES QueueTimers 处理设备变化与中止，消除跨层写入。原报告的历史中止误算未证实。|
|013|交互式集群故障先确认再清除，即使没有 Permit 也适用。预设自动恢复场景有独立兼容规则。|
|014|区分历史和本次基线，按文件保存实际字节摘要。|
|015–016|阻塞时禁用不适用的运行操作。确认后版本变化须重新核对并填写理由，界面说明原因。|
|017–018|批次检查器展示当前提交下逐片位置。SPC 点选联动共享晶圆选择并补充 Trace 翻译。|
|019–020|归档继承语言，导航换行。390 px 检查导航，宽表仍可滚动。旧页面未全面翻译。|
|021|发起写入前记录发送，应答沿用原提交。52 对消息核对顺序与关联。该时间表示发起发送，不证明对端送达。|

## 本轮验证

- .NET 11 Release 全量 507 通过，前端 33 通过，均 0 失败、0 跳过。首次后端 3 项失败的记录保留在上级目录，修正后以 final/regression.trx 为准。前端构建有大包提示。
- CLI 对 gate3d2_cluster、gate4a_scheduling_lab、gate5b_process_control_lab 分别在线运行并回放，逐对比较 StateHash，一致。原始日志为同名 .log、.jsonl 和 -replay.log。
- 本机独立 TCP Host 与工作台见 host.log、protocol.log、process.log、browser/、scheduling.log。首次 cluster.log 在等待结束时仍为 Running。恢复断点后显式重设加速，原终态与两次加工断言通过，见 recheck/cluster.log 和 recheck/cluster/frames.json。归档三种分辨率各 14 项检查通过，见 archive.log。
- 复验可在仓库根目录执行 `dotnet test FabTwin.sln -c Release -m:1`、`npm.cmd --prefix frontend test`。运行 `./scripts/Start-FabTwin.ps1 -Port 17911` 后打开 [Live Studio](http://127.0.0.1:17911/live)，新建 FDC 故障实验室，按照[指南](02_USER_GUIDE.md)复核阻塞与人工处置。已启动时直接打开。仅验证本机仿真，未验证外厂设备、真实工艺校准或 SEMI 合规性。

## 候选校验

从仓库根目录运行 `node scripts/Verify-ReviewCandidate.mjs artifacts/gate5b/review-fixes/w1-01/candidate-manifest.json`。清单包括 Git 跟踪文件和未忽略的新文件，artifacts/ 下仅收录归档测试直接读取的 Git 固定文件 `artifacts/gate3b/scenario-verification.json`。按相对路径序排列，文件字节 SHA-256 映射经紧凑 JSON UTF-8 再取 SHA-256。换行转换会影响结果。
