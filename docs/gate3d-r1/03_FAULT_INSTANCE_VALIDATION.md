# 03 故障实例

FaultId 包含由会话限定的命令身份。故障原因可重复。确认提升实例版本，清除后实例只保留历史。会话 revision 与实例版本分别防止过时提交。

|编号|验证路径与结果|
|---|---|
|FR-01、02、17|A，RecoveryR1 和两种浏览器顺序，连续 A1/A2 身份不同|
|FR-03–05、07、18|A，旧决策在新 revision 下也得到 409|
|FR-06、15|A，确认后用旧版本拒绝，新版本合法处置|
|FR-08–10|A，false、缺省、空理由、空白操作者拒绝|
|FR-11–13|A，设备、腔室、跨会话身份不匹配拒绝。追加同设备、同版本、同原因异会话请求|
|FR-14、22|A，相同命令重放无新提交，变更内容 409|
|FR-16|A，AB、BA 均验证首个清除后另一个仍阻塞|
|FR-19、20|A，InterlocksR1.mjs 维护和 Local 分别保留物理暂停，故障本身已清除|
|FR-21|B 非法释放被拒，C 无效目标证据拒绝恢复|

脚本 scripts/RecoveryR1.mjs 在每个非 200 后比较状态、revision、提交、队列长度、指标、业务状态和时间。LiveOperationsTests 另校验拒绝前后的状态与待执行队列摘要。证据 entries.json、AB/browser.json、BA/browser.json、final.trx。
