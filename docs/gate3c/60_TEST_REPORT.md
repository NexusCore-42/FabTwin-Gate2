# 60 Gate 3C 验收记录

2026-12-13，Windows，分支及基线见 [00](00_PRODUCT_VISION.md)。总评 **PARTIAL PASS**。以下均以 artifacts/gate3c 为相对根。未提交、未推送。

## 回归

| 执行 | 结果 | 证据 |
|---|---|---|
| 起点 | 后端 274，前端 17 通过 | baseline |
| 恢复专项 | 49 通过 | [04](04_RECOVERY_CLOSURE.md) |
| 操作与规则专项 | 21 通过 | integration/operations-rules.trx |
| 最终 dotnet test FabTwin.sln -m:1 | 305 通过、0 失败、0 跳过，5 分 17 秒 | acceptance/exact.trx |
| npm --prefix frontend test | 22 通过、0 失败、0 跳过 | acceptance/node.log |
| Release 服务和 Vite | 构建成功，视口分块体积警告 | integration/exact/start.log |
| 浏览器 | 54 张 Live 截图，旧归档 42 项检查 | [62](62_BROWSER_VERIFICATION.md) |

保留失败记录。首次 304 项运行有 9 个 CLI 子进程报告 hostpolicy.dll 缺失，未改依赖，重跑 304 全通过，未确定环境瞬态故障根因。随后新增精确停时反例，API 曾因 4 µs 无事件而错误要求已提交 Clock。保留 PauseAt 的事件边界语义，用 RunThroughTime 明确提交空档时钟，新增测试证明 4 µs 无物料改变、重复停时无副作用、5 µs 事件仍待执行。早期在线指标曾漏计初始与派工提交，统计窗口也曾止于 99 µs。现已核对全量指标并将单批窗口统一到 250 µs。

## C01–C28

| 编号 | 操作与实际观察 | 证据 |
|---|---|---|
| C01–C04 | 独立会话、启动、暂停期间提交不变、原运行继续完工 | LiveChecks，live-browser |
| C05–C06 | 步进一个提交、精确停时、演示倍速与加速同结果 | integration/exact/comparison.json，latency.json |
| C07–C08 | 创建后为 Created，释放后才进入生产，错误数量拒绝 | integration/exact/api/manual.json，浏览器 LAB-001 |
| C09–C11 | 运输、到站、实物槽位及加工通过审计，可查看晶圆与作业 | 05–09 截图，生产报告 |
| C12–C13 | 腔室和载货 OHT 故障暂停为 RecoveryRequired，恢复后各完成 2 片加工 | equipment、loaded 及对应 recovered 文件 |
| C14–C16 | 响应丢失，实际 Completed、Host Running，审批后完成一次结算 | communication、authorized，截图 18 |
| C17–C18 | 刷新与离线单步后重连，最终日志相同 | network/browser.json |
| C19–C20 | 历史版本写入被拒绝，原提交不变，可返回实时 | LiveChecks 和浏览器 |
| C21–C22 | 保存、新分支、原运行与恢复运行一致，服务重启后恢复第 38 次提交 | comparison.json、restart.json |
| C23 | 归档重开，终态前缀回放与归档哈希一致，禁止写入 | Check-Saved.mjs |
| C24–C26 | 多会话隔离、重复请求无额外提交、错误运行及旧版本拒绝 | LiveChecks 和前端合并测试 |
| C27 | 六批经真实 API 完工，见下节 | simulation/candidate |
| C28 | 旧版归档可打开，三个视口均验证 | browser/archive |

API 场景其他结果见 integration/exact/api。carrier 在身份不符时保持 AwaitingDisposition，未启动加工。partial 在物料检查后受控终止，business=Failed，工序结算 0。contention 在背压解除后完成。故障处理正确不等于成功生产。

## 独立事实回放

PASS。gate3b-replay 读取 359,113,697 字节，原始 SHA-256 为 58de8a377ce3ee0cd099f0f92fbfaa5513d73dd1c2e67c144ef52fd48cf43e50。Compare-Six.mjs 校验 30,874 次提交、终态哈希和全部领域指标相等，在线及回放审计均通过。见 [比较结果](../../artifacts/gate3c/simulation/candidate/comparison.json) 和 [回放不变量](../../artifacts/gate3c/simulation/candidate/replay/invariants-report.json)。独立回放只读取提交记录，未重新下达生产指令。

## 确定性和六批

单批 CLI Headless 与 1×、10×、加速、暂停继续、检查点分支、浏览器断线继续的 JSONL 原始字节 SHA-256 均为 1406184095d0bffe334b0203d7f0ed00292b18bd03ef4ee7266023ad2e032058。159 次提交，最终状态 37ec42862b539110059f70867cd28a671732b8619ada2aa81303b32cc197a2ac。未重排日志，逐项比较领域 KPI 和审计结果。控制文件独立保存。

六批运行 60dad2df216f46f0b45464deb898c8a5，30,874 次提交、6 批、150 片、72 个唯一 Visit、144 个运输订单均完成、1,800 次加工、WIP 0。两次在线运行最终哈希均为 319a3c87c1c317c23faf0d26e8febfc8d0c3b164a7848a2e33dfca3ef36d3bce。使用修正统计后的 candidate 作为指标基准，旧版 verified 仅作对照。候选服务运行在精确停时修复之前，六批直接运行至上限，未使用中间停时。精确停时修复后的服务已重新验证单批全矩阵。
