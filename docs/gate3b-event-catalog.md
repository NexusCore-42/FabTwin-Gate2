# Gate 3B 命令和事实

Gate 3B 使用独立模型清单 `gate3b-production-v1`，场景架构版本为 4。此版 MES 命令和事实使用现有信封的 schema 1。

| 输入 | 路由 | 结果 |
| --- | --- | --- |
| MES 配置、准入、虚拟投片 | CLI 启动参数及 MES 内部定时器 | 配置、Lot 接纳和投片事实 |
| `mes.hold`、`mes.release-hold`、`mes.cancel` | MES，结合正在处理的访问和预期版本 | Hold、恢复或合法取消事实 |
| `mes.open-visit` | 保持单写者的同刻调度屏障 | 建立唯一工序访问并切入待派工 |
| `mes.dispatch` | 重新核对设备资格、状态、Carrier 和访问版本 | 派工决定或已变化的不可派工理由 |
| `mes.advance` | 复核访问版本与当前权威证据 | 访问推进、Hold 或原子结算 |
| `mcs.request` | 既有 MCS 和 Fleet | 已关联的运输订单、执行和保管权事实 |
| `eap.send` | 既有延时链路 | Host 请求、收到响应或超时，设备仍以独立事实提交作业 |
| 设备故障与恢复 | Availability Phase | 联锁、暂停、剩余时长恢复、过期定时器拒绝 |

一次访问的在线因果顺序是入站交付和清算、EAP 核验、设备运行、归还、出站交付和清算、MES 结算。JSONL 保存事实顺序和批次边界，回放通过既有 reducer 重建状态。
