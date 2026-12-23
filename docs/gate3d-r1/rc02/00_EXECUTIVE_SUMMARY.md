# FabTwin Gate 3D-R.1 RC02 验收摘要

**PARTIAL PASS / CONDITIONAL GO**。制造关键回归通过，剩余 RC02-013 为历史访问性能波动。可在用户确认后开展 Gate 3D.2 设备域建模。本次未开发下一阶段。

工作区 D:\code\fab，候选摘要 c7df825dacd12b2a31b40a96e91b7215da15370469ac8067fa3078a9a9fd4d5a。基线与原始反例见 [01](01_BASELINE_AND_RED_TESTS.md)，清单和构建见 [07](07_FULL_REGRESSION.md)。机器可读结果见 [acceptance-summary.json](acceptance-summary.json)，本地原始证据根为 artifacts/gate3d-r1/rc02/。单独构建、主套件及另行运行的六批分别列出，未把主套件的 NOT RUN 改为通过。

|验收项|原始结果|RC02 结果|证据页|结论|
|---|---|---|---|---|
|Chamber Slot Validity|槽 2 误放行|非法槽拒绝|01、02|通过|
|Exclusive Occupancy|同槽双占误放行|重复占用拒绝|02|通过|
|Resource Capacity|验证缺口|多容量合法与超限对照|02|通过|
|Work Material Consistency|集合校验不足|多、少、重复均拦截|02|通过|
|Recovery Rejection Atomicity|错误恢复提案|非法请求无制造副作用|02、09|通过|
|Fault Instance Freshness|既有行为|同原因不同实例及旧版本拒绝|03|通过|
|Recovery Entry Equivalence|需回归|新旧入口、维护、Remote|03|通过|
|E10 Material Evidence|组合缺口|B/C 隔离与真实流程互证|03|通过|
|PS-10 Resource Waiting|待验证|等待后完成|04|通过|
|PS-11 Deadlock Classification|待验证|闭环、余量与释放对照|04|通过|
|PS-17 Mixed Production|待验证|另一批先完成|04|通过|
|Cross-Tool Mesh Consistency|待验证|真实对象与账本匹配|05|通过|
|Historical Correctness|已有索引|大日志 176 次热查询一致|06|通过|
|Historical Performance|RC01 达标|四轮有两轮超标|06|P2 未关闭|
|Backend Full Regression|336|363 通过|07|通过|
|Frontend Full Regression|28|28 通过|07|通过|
|Browser Verification|已有部分覆盖|补跨设备、恢复、长文本|05、07|通过|
|Six Lot Acceptance|历史基准|最新候选在线与回放相等|08|通过|
|Candidate Integrity|263 文件|268 文件，首尾一致|07|通过|
|Gate 3D.2 Admission|待复核|无已知阻塞性制造问题|12|有条件准入|

[不变量](09_INVARIANT_REPORT.md) · [问题登记](10_ISSUE_CLOSURE_REGISTER.md) · [独立复验](11_INDEPENDENT_ACCEPTANCE.md) · [准入边界](12_GATE3D2_ADMISSION.md) · [未执行与技术债](13_REMAINING_TECHNICAL_DEBT.md)
