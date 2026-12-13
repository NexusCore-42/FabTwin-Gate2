# Gate 3C.0 恢复闭环

## 端口响应丢失

旧路径仅对 PJ、CJ、启动及加工挂起建案。现在 MES 在生产挂起批次内同时记录 Lot、Visit 与恢复责任。端口验证、槽图验证、授权、撤权四类响应超时进入 `AwaitingDisposition`，待执行动作为 `QueryOriginalCarrier`。保留 CLI 旧场景的 `waitingForExternalInput` 退出分类。界面查看实际案例状态和版本。明确拒绝、独立 Hold 等不能按超时放行，只能进入工程复核。

1. 在正确案例版本提交 `mes.authorize-recovery`，记录操作者、原因和动作。重复批准或过期版本遭拒绝。批准生成唯一查询号，发送 `carrier.read`，不重发原命令。
2. MES 校验超时的原请求、设备、端口、载具、Host 最新观测版本、保管代次、载具位置、逐槽冻结清单、物料预留和对应阶段的验证标志。撤权要求已完成 ID 和槽图验证、访问已解除且全片归盒。
3. 验证失败时继续挂起，新的处置需要新的版本。确认成功恢复原 Visit 阶段，经原派工屏障复核后才能继续后续事务。出站仍需通过设备端 E84 互锁。独立审计根据实际设备验证事实和原请求号校验端口最近一次操作及载具代次。
4. 端口案例 ID 形如 `recovery/visit/5/lot-a/1/0/1/RevokingAccess`。案例版本从 1 开始。CLI 测试用例在 110 µs 发送批准，第二次批准不得触发额外出站。实时会话应读取当前案例的版本，不能按固定时间猜测。

可信边界沿用生产环境模拟内的中央物料台账。MES 经 EAP 读取设备观测。原命令 ID 与设备写入的关联由独立审计交叉核对。对已丢失的旧归档仍可以读取事实，新增审计会报告没有责任案例的旧生产挂起。没有实施硬件读取或任何已认证的 SEMI 协议。

## 部分加工与受控终止

物料位置证据来自 Material。设备仅在实际中断加工时标记 `Interrupted`，不会把全部未完工晶圆推定为已中断。遇到已确认的作业中止或失败，案例按晶圆保留 `Processed`、`Unprocessed`、`Interrupted` 及位置和版本，空位置表示未确认。对账期间首次查得中止也会转入检查。

- `MaterialInspection` 要求显式批准并重新核对终止作业、载具、成员、位置和相关预留。存在未确认位置或仍在搬运的晶圆时继续等待检查。
- `ControlledTermination` 需要新的显式批准及一致的检查结果。Lot 和 Visit 进入 Failed，案例关闭。原加工记录与物料位置保留，不结算工序、不发出站订单、不自动返工。
- `EngineeringReview` 是安全停留点。缺少已执行证据、其他独立 Hold 或无法解释的拒绝不能直接按原作业完工放行。尚未提供返工、手动搬片或强制放行。

## 完工监护

新配置使用 `eap.definition.completionPolicy`，deadline 相对于原 Start 请求。budget 中 interval 是相邻监护间隔，maximumAttempts 是总查询次数上限，total 是自首次监护起的虚拟时间预算。单位均为微秒。

```json
{
  "completionPolicy": {
    "deadline": {"microseconds": 500},
    "budget": {
      "interval": {"microseconds": 50},
      "maximumAttempts": 8,
      "total": {"microseconds": 1000}
    }
  }
}
```

独立策略优先。保留历史 faults.completionDeadline 及 faults.monitoring。旧式指定丢失具体 CJ 完工报告而未配置查询的夹具仍在 150 µs 升级。空故障配置及无关故障不会启动隐式计时。监控策略、实体加工耗时、通信事务超时和运输超时相互独立。

## 验证

`tests/FabTwin.Tests/Integration/RecoveryClosureTests.cs` 增加 9 例。使用 Closure 独立编译配置，连同既有生产、入站、Host 边界、小场景用例，49 项通过，0 失败，0 跳过。第一次沙箱内 VSTest 未连上 testhost，获批重跑的有效记录为 `artifacts/gate3c/recovery/closure-verified.trx`。

```powershell
dotnet test tests/FabTwin.Tests -c Closure -m:1 --filter "FullyQualifiedName~RecoveryClosureTests|FullyQualifiedName~Gate3bProductionTests|FullyQualifiedName~Gate3bArrivalTests|FullyQualifiedName~HostBoundaryTests|FullyQualifiedName~SmallProductionScenariosHaveExpectedCommittedOutcome"
```

独立 CLI 日志与输入保存在 `artifacts/gate3c/recovery/run104225/`。这些验证只涉及内核与 CLI，浏览器由集成验收单独验证。

| 实验 | 结果 |
|---|---|
| 身份、槽图、授权、撤权响应分别丢失 | 四次均经批准和只读查询继续，完成一次出站及一次工序结算 |
| 撤权读回也丢失 | 保留源端口与案例，仅有入站订单 |
| 撤权读回发送后断点 | 续跑与连续运行日志逐字节相同 |
| 42、47、51 µs 分别下发中止 | 中断加未加工、已加工加未加工、已加工加中断。均经检查后受控终止 |
| 200 µs 长加工，无 faults 对比空 faults | 工序结果与提交数一致 |
| 显式监护过短 | 挂起并保留责任案例 |
| 丢失完工报告并配置监护 | 读回确认后完成 |

仍需扩展多重独立故障、同一端口换盒后人工伪造迟到回执、控制作业失败与物料未知同时发生的专项对抗测试。当前没有为了验证此类情形制造虚假物料缺失。
