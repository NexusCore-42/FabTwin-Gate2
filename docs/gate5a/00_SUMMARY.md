# Gate 5A · 设备通信

两轮独立复审 **PASS**，等待用户验收。候选尚未提交。请使用当前工作树，复核 [验收数据](acceptance.json) 和 artifacts/gate5a/review-01/candidate-manifest.json。项目仍在 feat/fab-twin-engineering-studio-ui。

在 Windows 仓库根目录运行 `pwsh -NoProfile -File scripts/Start-ProtocolLab.ps1 -WithHost`。打开打印的 Live URL，点「通信」，再点「运行」。见[用户指南](02_USER_GUIDE.md)、[接口说明](01_PROTOCOL_INTERFACE.md)、[测试记录](03_ACCEPTANCE.md)。

## 实现

- Protocol Lab 复用 gate4b_recipe.yaml 的 etch-a、ch-a、两片晶圆和 v2。LiveSession 通过既有会话锁、LiveOperations、Submit 与设备领域处理器执行远程命令。设备暂停有单独的 OperatorHold、工时和版本，旧完成事件不能再次结算。此实验在每片开工时设置教学停点。已有 MES/EAP 仍负责创建、启动和结束作业。
- Secs4Net 3.1.0（MIT）仅进入 Server 适配器，用于数据项编解码。小型 HSMS-SS 被动端点直接使用 .NET TCP，以便在解码前限制长度和树深度，保留报文头、原始字节、事务和提交号。独立 Python Host 仅用标准库。设备通信不依赖 UI 的刷新。
- 设备提交后才将现场事件加入有界发送队列。只读历史和回放没有外连。网络时钟不参与虚拟时间排序。通信断开撤销协议侧授权，保留实际加工状态、故障、保管权和预约。
- G4B-01 已修复。集群恢复从活动 CJ/PJ 及工作项核验操作、设备、腔室、晶圆范围、配方及摘要，再使用已冻结时长。Setup、分阶段和无版本路径仍使用原有工时。停用不回写已绑定快照。非法剩余时间仍被拒绝。

## 边界

这是本机、单设备、单连接的工程子集。无正式 SEMI 一致性认证、真实设备接入、动态报告定义、完整 GEM300、远程 START 或 Recipe 写入。协议端点的实时记录保留最近 400 条，历史归档只保存制造证据。其他 Host 的独立互操作留待复核。
