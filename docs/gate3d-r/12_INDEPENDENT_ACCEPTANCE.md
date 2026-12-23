# 独立复验记录

本轮由实施者以独立进程、测试和只读证据交叉检查，尚未由外部人员签字。R 为 artifacts/gate3d-r/r-1797763923601。U 为 R/checked/df454d884a3a43f8ad02f1c53abd7584。原始日志和截图本地保留，不随 Git 分发。

- R/recheck-build.log、inspector.log、inspector-tests.log 分别记录 Release 构建、前端构建和 Node 测试。原归档 fixture 另从仓库复制，未代替本次仿真。
- U/summary.json 使用 7459、SkipBuild、IncludeBrowser、IncludeLongRun、IncludePerformance。独立服务已正常退出。U/results.trx 记录 323 项。后增 4 个真实恢复命令规划反例与对照，R/supplement2.trx 全通过。反例仅向独立读取视图提供不同证据，验证不提出恢复事实和完成调度，不改现场账本。
- U/AB 与 U/BA 的浏览器截图及 JSON 覆盖双故障、顺序互换、历史和相机。R/studio 的 1440、1920、2560 三种宽度执行既有交互脚本。U/interior.log 与 geometry.log 首行路径相对于 R/recheck。
- U/invariants.log、U/evidence 和 U/replay.log 覆盖状态核验、负控、CLI 和在线回放。R/combination.json 记录内部场景启动响应超时叠加腔室故障。该场景没有完工监控期限，注入丢失完工报告被拒绝，单独有期限场景保留回归。
- 六批在独立 7453 的较早副本单独执行 LiveChecks.mjs six、gate3b-replay 和 Compare-Six.mjs。R/long/comparison.json 验证 6 批、150 片、72 个工序访问、1800 次加工，30,874 次提交，在线与回放领域指标和 StateHash 相同。该副本早于后续审计和状态分类修订，不能计为最新构建的六批全量复签。U 中 six 明确标记 NOT RUN。
- 留存失败证据。R/accept 的 7458 经代理健康检查出现 502，脚本失败退出，核对服务 PID 后关闭，改用回环直连后 7459 通过。R/supplement.trx 的初版测试在初始化前读取，改为 1 µs 读取后复验。R/backend.log 在受限环境记录 Windows 快照文件重命名错误，未改动持久化语义。

正式判定以 00 和 11 的范围为准。脚本执行通过不表示所有业务门禁签收。

最终复验在相同 recheck 副本使用 dotnet test FabTwin.sln -c Release -m:1 --no-build --logger "trx;LogFileName=confirmed.trx" 并指定 R 为输出目录。327 项均通过，0 失败、0 跳过。R/confirmed.trx、confirmed.log 使用正常 Windows 文件系统。R/backend.trx、backend.log 保留受限文件系统 33 项失败记录，复测未修改程序或断言。
