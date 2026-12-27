# Gate 5A 验收记录

## 两轮独立审查 · PASS

原审查对话第一轮通过并提出一项 P2。G5A-01 已修复，2201 和 2303 的事件原因附带新建作业及搬运晶圆 ID。第二轮独立检查 311 项文件，30 条 S6F11 均保留十字段，5 条目标事件与制造事实逐条一致，无必修项。报告在 Documents/ChatGPT/FabTwin/FT-G5A-AUDIT-01 和 FT-G5A-AUDIT-02 下的 REVIEW.md。

整改后开发侧全量回归为后端 482、前端 30 全通过，均无失败与跳过。Release 零错误零警告。复跑 TCP、工作台和离线回放通过，122 个事实批次无违规。最终清单及本次日志使用 artifacts/gate5a/review-01/，哈希和会话见 acceptance.json。独立复审另跑 TCP、工作台及回放，未重复全量单元测试。候选等待用户验收。

## 初版验收记录

本轮开发验收 **PASS WITH KNOWN LIMITATIONS**。全部原始材料在 artifacts/gate5a。候选和关键证据 SHA-256 见 [acceptance.json](acceptance.json)。清单包含工作树未提交及未跟踪源码。文档、生成目录和运行时数据不参与源码摘要。

|检查|实际结果|证据|
|---|---|---|
|G4B-01|修复前 3 通过 2 失败，两项 v2 均触发 REMAINING_TIME_INVALID。修复后 5/5 通过。已加工 3 µs 后故障 40 µs，v1/v2 剩余 7/32 µs，停用不影响恢复。伪造剩余时间超过绑定时长被拒绝。|before-tests.log、rms-tests.log|
|Release|0 错误，0 警告|build-release.log|
|后端|482 通过、0 失败、0 跳过。含原有六批重入、5 个恢复用例及 6 个协议用例。|gate5a.trx、test.log、units.log|
|前端|30 通过、0 失败、0 跳过，类型检查和构建通过，有 Three.js 大分块提示。|node.log、frontend.log|
|独立进程|真实 TCP、选择、Linktest、Online、Offline、Local 拒绝、设备暂停恢复、报警、配方查询及停用、重连、时钟暂停、端口冲突、相同 System Bytes 重传均通过。初轮测试脚本错误地将晶圆对象放入集合，已改按 ID 核对。|final-tcp.log、host.log、launch.log|
|超时与隔离|连接未 Select 触发 T7。未应答断线清理，重连旧 ACK 及 T3 迟到 ACK 均 Unmatched。|lifecycle.log|
|协议工作台|启动和停止、三语切换、筛选 2301、S6F12、S5F2、设备故障与人工恢复、切换三维、两片完成。浏览器自动化代为接受确认对话框。|browser-final.log、protocol/*.png|
|旧场景浏览器|Recipe Lab 的 v2 冻结及 v3 拒绝、Scheduling Lab 的策略对比及 Mix、Vacuum Cluster 含恢复，三个脚本均退出 0。|recipes.log、scheduling.log、cluster.log|
|回放|会话 b77e02061abc46bda279f55164e15fd6。终点在线与历史状态结构相同，CLI 离线回放与历史哈希一致，183 次提交，122 个事实批次，2 开始、2 完成、1 结算、0 违规。|replay.log、replay/invariants-report.json、replay/production-summary.json|

## 可复验路径

使用独立端口启动当前 Server 并保留服务运行；脚本另建会话。若另有 Host 占用下面测试端口，请替换为未占用的端口。以下命令使用本轮 HTTP 端口。请为复验输出选新目录。

```powershell
dotnet build FabTwin.sln -c Release -m:1
dotnet test FabTwin.sln -c Release -m:1
npm.cmd --prefix frontend test
npm.cmd --prefix frontend run build
py -B scripts/test_protocol.py 17752 19501
node frontend/scripts/protocol.mjs 17752 artifacts/gate5a/check 19503
node frontend/scripts/recipes.mjs 17752 artifacts/gate5a/check-recipes
node frontend/scripts/scheduling.mjs 17752 artifacts/gate5a/check-scheduling
node frontend/scripts/cluster.mjs 17752 artifacts/gate5a/check-cluster
dotnet run -c Release --project src/FabTwin.Cli -- gate3b-replay artifacts/gate3c/sessions/b77e02061abc46bda279f55164e15fd6/events.jsonl --report-dir artifacts/gate5a/check-replay
```

重新创建会话时，命令 ID 包含新的运行身份，不能将不同输入的终态哈希当作相同输入验证。协议脚本检查每次会话各自的在线及历史状态。

## 尚未验证或不在范围内

第三方商用 Host、正式 SEMI 合规、T8 逐字节精确定时、3002 专项对线、全量故障矩阵均未验证。未另跑历史六批大型 CLI 回放。只读固定 PPID、固定事件报告、本地单连接。原始报文环形记录不跨重启恢复。跨连接重复指令需要 Host 重新查询。没有启动下一阶段。
