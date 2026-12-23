# 07 冻结候选回归

RC02 源文件摘要 c7df825dacd12b2a31b40a96e91b7215da15370469ac8067fa3078a9a9fd4d5a，共 268 个文件。候选构建 ID 542e3ce9-5664-4d4c-9476-7de7aea20751，API 3d-r1.2。验证端口 17521 与 17522 的服务使用同一 Release 构建。源摘要不包括报告或 Git 元数据。见 freeze.json、candidate-manifest.json、S/service.json、S/end-manifest.json。

|项目|实测|记录|
|---|---|---|
|.NET restore、Release 构建|完成，0 警告、0 错误|restore.log、build.log|
|前端 build|tsc --noEmit、Vite 成功。独立 lint 为 NOT CONFIGURED|frontend.log|
|dotnet test FabTwin.sln -c Release --no-build -m:1|363/363，无跳过，3 分 38 秒。RC01 为 336|S/tests.log、S/results.trx|
|聚焦子集|Chamber 27，Host、Live 与 Fleet 77，均包含在全量内|S/chamber.log、S/e10.log|
|npm.cmd --prefix frontend test|28/28，无跳过|S/node.log|
|HTTP|旧入口和新入口、过期版本、双故障、维护和本地模式、通信异常、人工授权、运输争用、档案与恢复|S/recovery-http.json、S/interlocks.json、S/fault-results.json、S/live.log|
|在线、CLI 与回放|single 159 次提交，interior 431 次提交|S/replay.log|
|真实浏览器|AB/BA、恢复中心、设备内部、跨设备、几何、语言、断网、布局和场景隔离通过|S/AB、S/BA、S/interior、S/cross、S/isolation、S/layouts、S/network|
|25 片|完成 25 片，25 个关联加工运行，守恒通过|S/full/production-summary.json|
|变形回归|完整模式 431 提交、1,287,911 字节，紧凑模式 287 提交、839,228 字节。各重复 3 次，同模式哈希一致，跨模式排除 RobotTransferProgress 后业务轨迹等价|S/performance.log、S/perf|

原内部场景覆盖 Robot、Buffer、Load Lock、腔室工艺与归槽，既有测试还检查旧事件、中止、重复故障及断点。具体测试名见 TRX。不能把一项组合测试计作多个独立通过项。

S/summary.json 对应 17522 进程，退出码 0，脚本自动关闭自有服务。因复用已冻结构建，restore、backend、frontend 在该次脚本中为 NOT RUN，另有独立构建记录。六批与其回放、历史也在另一进程独立验证，见 08、06。不得只根据 S 的退出码作准入决定。
