# 01 基线与复现

项目 D:/code/fab，feat/fab-twin-engineering-studio-ui，起点 9ed4ad3e6c45d7a6dba9604038e9186dca0efeb0 加当时未提交的 Gate 3D.2 工作树。没有回退或覆盖独立审核副本。已读取 review-3d2-01 的 REVIEW、GateAudit、ChamberAudit、TRX 与构建和浏览器记录。原审查为十例五败，另九个腔室时点通过。此前 RC02 的六批和性能证据只作历史对照。

本组文档 B 指 artifacts/gate3d2-r/baseline，S 指本轮统一入口生成的 GUID 目录，以最终摘要为准。B 下 git-status.txt、environment.txt、source-manifest.json 和 source/ 保存修改前记录。原摘要 15e5778152a39f32e34485912421c0371925f300678b42c8a86f51c63b49bb19，272 文件。系统 SDK 解析失败，按 global.json 使用本地隔离 .NET 10.0.401，下载包与 Microsoft releases.json 的 SHA-512 一致。未修改系统。B/baseline-build.log 零错误警告，baseline-tests.trx 为 374/374，baseline-node.log 为 28/28。

先将十例写为 partial ChamberRecoveryTests.GateAudit，在真实生产会话注入设备故障并确认最新实例。用 EvidenceView 隔离异常物料与状态，再调用真实 EquipmentModule 生产处理器的 Plan。观察草稿，未提交非法事实。B/independent-red.log 和 independent-red.trx 为五红五绿。没有把正常 UI 描述为可以伪造账本。
