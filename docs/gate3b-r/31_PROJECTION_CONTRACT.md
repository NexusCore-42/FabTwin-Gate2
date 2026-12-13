# 投影契约

```mermaid
flowchart LR
 JSONL --> HashChain --> CommitSequence
 CommitSequence --> DirectLocation
 CommitSequence --> DeliveredObservations
 CommitSequence --> Transactions
 CommitSequence --> JobTransitions
 DirectLocation --> ReplayHash
 ReplayHash --> Index
 DeliveredObservations --> Index
 Transactions --> Index
 JobTransitions --> Index
 Index --> Gzip
```

默认生成器读取历史 ZIP。--acceptance 读取完整实验 run-1 原始 JSONL 与报告，输出单独目录。以下命令在仓库根目录执行。其他实验可用 FABTWIN_ACCEPTANCE_DIR 指向包含 run-1、run-2、replay、resume 的实验目录。

```powershell
node frontend/scripts/project-gate3b.mjs --acceptance
node scripts/verify-production-projection.mjs
npm --prefix frontend run build
npm --prefix frontend run test:browser -- --acceptance --output ../artifacts/gate3b-r/browser/acceptance
```

gate3b-integrated.json 包含轨迹、时间窗和 indexHash。commit-index.gz 保存全部提交的时刻、Fact 摘要与因果坐标，引用 runId 和 replayHash。浏览器校验索引摘要、时序、数量及坐标。独立扫描另从原始 JSONL 核对每一条物料移动。完整载荷仍需回查原始日志。
