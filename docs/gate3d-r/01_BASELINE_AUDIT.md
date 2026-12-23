# 基线与证据

真实根目录 D:/code/fab，分支 feat/fab-twin-engineering-studio-ui，HEAD 6b8f582cf826faea25eb95262fd658c023c9e0de。工作树包括未提交的 3D、语言和测试。R = artifacts/gate3d-r/r-1797763923601，后续路径相对此目录，属于本机证据。environment.json、status.txt、base.patch 和 baseline 源副本一起界定起点，单独 checkout HEAD 无法复现。

读取 src/FabTwin.Equipment/EquipmentResources.cs 的 ChangeFault、src/FabTwin.Cli/LiveOperations.cs 的 Build、src/FabTwin.Server/LiveSession.cs 的 Classify、frontend/src/live/Operations.tsx 的 Inspector 及 ToolInterior.tsx。独立 7451 基线在 interior 运行到 85 µs，连续注入 A、B。Stage 暂停，业务仍显示 ProductionRunning。无 cause 的恢复返回 400，显式清除 A 后 B 依然生效。最后解除 B 可完成。证据 before.log 与 red-api.log。red-ui.log 另证缺少模块身份。旧实现已有物料、版本和多原因互锁。

```mermaid
flowchart LR
 UI[旧 Inspector] -->|仅设备 ID| CLI
 CLI -->|唯一原因才能推断| EQ[Faults 集合]
 EQ --> Jobs[Stage / Chamber / Transfer]
 Jobs --> Ledger[Material]
 EQ -->|耗尽时检查| Session
```

基线 Release 构建 base-build.log，原内部场景 before.jsonl、before/production-summary.json。未对原始未修改副本执行全部测试，不能把历史数当作本次实测。
