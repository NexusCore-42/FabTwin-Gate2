# Studio 应用分层

工作台作为独立的 React、TypeScript、Vite 项目运行。现有 .NET 解决方案负责生成 Gate 3B 证据。Studio 读取经校验后投影的静态数据集。

| 层 | 实现 | 职责 |
| --- | --- | --- |
| 配置与投影 | `frontend/scripts/project-gate3b.mjs` | 从 Gate 3B 的真实提交及报告导出浏览器所需的状态、关系与时间线 |
| 数据适配 | `frontend/src/adapters` | 加载、版本校验及完整引用检查 |
| 应用上下文 | `frontend/src/app` | 路由选择、共享对象选择、收藏、面板布局及事件焦点 |
| 呈现 | `frontend/src/components` | 对象树、检查器、工程时间线、运行指标和事实列表 |
| 场景 | `frontend/src/visualization` | 3D 实体映射、相机、图层与命中选择 |

M1–M2 采用浏览器 Hash 路由以便静态部署。已选对象、归档标识和所选事件由应用壳持有，切换导航时继续可用。工程软件可在本机通过 Vite 预览。

```mermaid
flowchart LR
    G[Gate 3B 日志与报告] --> P[只读投影]
    P --> D[已校验 Studio 数据集]
    D --> A[导航与选择上下文]
    A --> T[对象树]
    A --> V[三维场景]
    A --> I[检查器]
    A --> E[真实时间线与事实]
```

将来接入运行控制与实时传输时，数据适配器需要稳定运行 ID、原子批次序列、快照水位和恢复点。客户端通过正式命令接口提交控制请求。
