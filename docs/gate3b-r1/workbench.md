# Gate 3B-R.1 异常工作台

归档模式只读。前端没有签发批准、解除 Hold 或重发作业的入口。

- `frontend/scripts/project-gate3b.mjs` 从 JSONL 中读取已提交事实，保留提交序号、批内下标、消息及父因果标识。单独导出的精简时间线不能替代完整提交索引。
- `frontend/src/adapters/engineeringEvents.ts` 以精确的事件名和模块目录分类。请求超时是通信告警，证据过期是通信错误，生产挂起是生产错误。拒绝命令由提交结果识别，批内下标为空。
- `frontend/src/components/IncidentCenter.tsx` 按回放光标以前的最新案例版本统计，完整归档列表保留历史异常。点击证据、设备和晶圆跳到相应提交。只有记录的因果边标为父事件，共用请求、案例和关联号另行标注。没有送达证据不能证明丢包。
- R1-16、17 由 Node 测试覆盖。R1-18 使用真实 Chamber 故障，三个分辨率下追至提交 95、45 µs 的 wafer-a，位置 etch-a/ch-a。浏览器记录在 `artifacts/gate3b-r1/browser/{normal,interruption}/r8-browser-verification.json`。

在仓库根目录执行以下命令生成独立投影。输入目录需包含 events.jsonl 和 raw 下的 CLI 报表。输出位于各目录的 projection 下，保留默认归档。

```powershell
node frontend/scripts/project-gate3b.mjs --fault-run artifacts/gate3b-r1/hold
node frontend/scripts/project-gate3b.mjs --fault-run artifacts/gate3b-r1/authorized
npm --prefix frontend test
npm --prefix frontend run build
```

当前分类仅覆盖目录中的已知异常。新增事实需同步目录及测试。归档的 operator 是场景记录的操作者标识，不提供在线身份认证。
