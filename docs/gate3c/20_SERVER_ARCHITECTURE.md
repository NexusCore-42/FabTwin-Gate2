# 20–24 本地服务与一致性协议

## 20 服务边界

Kestrel 监听 IPv4 回环地址。默认 7319，同源静态页面，JSON 请求上限 65,536 字节。只允许预置场景和操作。无数据库、外网入口或真实设备连接。请勿通过代理暴露此服务。在一个工作目录使用一个服务进程。

## 21 REST

| 方法与路径 | 用法 |
|---|---|
| GET /api/health | 服务名、PID 与健康标识 |
| GET /api/scenarios | ID、名称、说明 |
| GET /api/sessions | 会话摘要 |
| POST /api/sessions | 例如 {"scenarioId":"manual"}，返回新会话全帧 |
| GET /api/sessions/{id} | 全帧，可附 ?since=revision 请求变更键 |
| GET /api/sessions/{id}/events?after=0 | 按提交号排他查询，最多 1000 条事实 |
| GET /api/sessions/{id}/history/{sequence} | 从日志重建指定提交，不能用作命令版本 |
| POST /api/sessions/{id}/{action} | 控制或业务命令，返回最新帧或新会话帧 |
| GET /api/sessions/{id}/stream | SSE 通知 |
| POST /api/shutdown | 管理脚本携带 pid 请求退出，退出前先保存 |

用 PowerShell 创建会话并推进一个提交。

```powershell
$api = 'http://127.0.0.1:7319/api/sessions'
$s = Invoke-RestMethod $api -Method Post -ContentType application/json -Body '{"scenarioId":"single"}'
$intent = @{runId=$s.runId;expectedVersion=$s.revision;commandId=[guid]::NewGuid().ToString('N');payload=@{}}
Invoke-RestMethod "$api/$($s.id)/step-commit" -Method Post -ContentType application/json -Body ($intent | ConvertTo-Json)
```

控制动作有 start、resume、pause、step、step-commit、speed、run-until、stop、checkpoint、restore、restart、archive。生产命令见 [操作目录](30_PRODUCTION_OPERATIONS.md)。参数错误检查 400，过期或状态冲突检查 409，切勿忽视被拒绝的原因。

SessionId 和 CommandType 分别来自路径 id 和 action，runId 由服务核对。目标对象来自 payload，经 LiveOperations 映射到命令 target，领域 CorrelationId 沿用 live/{commandId}。工程命令的来源为 studio/{actor}。控制日志记录 Accepted 或 Rejected，收到请求、提交输入、执行结果和业务终态需要分别从 HTTP、Input、执行提交及对应领域事实核验。尚未将这六个阶段封装为独立可查询的统一回执。路由前拒绝和身份校验失败也不保证有控制日志。

## 22–24 增量与重连

SSE 每约 80 ms 检查版本，变化时发最新元数据，空闲约 10 秒发送心跳。previousVersion 表示该流上一次发送的版本，允许多个提交合并通知。事件日志仍保留其原始顺序。帧包含运行身份、配置版本、虚拟时间、pendingCount、业务分类、审计、指标、最近 60 条事件以及按领域键组织的 state。delta=true 时以整个键替换，不能逐项拼接数组。客户端只合并同一会话、同一基线的更新。

useSession.ts 串行读取帧，检测断线、基线竞争或异常缺口后请求全帧。重连不自动重发生产命令。历史光标与实时帧分离，Return to Live 返回实时视图。服务重启后应回到大厅重新选择 Saved 或 Archived，普通内存会话不保证存续。

历史查询成本随前缀长度增加。事件分页按提交号，若第 1000 条截断同一批次，直接用最后提交号续页可能跳过余下事实。完整审计应使用原始 JSONL 和 CLI 回放。
