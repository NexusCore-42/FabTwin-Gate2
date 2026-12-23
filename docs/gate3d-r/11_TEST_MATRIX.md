# 验收矩阵

R 为 01 定义的证据根。未带 R 的路径相对统一验证输出，历史分次运行映射见 12。每行描述业务覆盖，不能相加当作测试用例数。

|Test ID|场景|前置条件|操作|预期|实际|结果|证据路径|
|---|---|---|---|---|---|---|---|
|A01|单批两片内部加工|原单批或指定 YAML|单批两片内部加工。|完成且审计通过|431 提交、两片一次结算|PASS|replay.log|
|A02|原单批直送场景回归|原单批或指定 YAML|原单批直送场景回归。|完成且审计通过|159 提交，与 CLI 等值|PASS|replay.log|
|A03|完整 FOUP 场景，当前配置允许时执行|原单批或指定 YAML|完整 FOUP 场景，当前配置允许时执行。|完成且审计通过|完成 25 片|PASS|full/production-summary.json|
|A04|连续多批运行|原单批或指定 YAML|连续多批运行。|完成且审计通过|完成六批|PASS|R/long/comparison.json|
|A05|原有多设备重入路线回归|原单批或指定 YAML|原有多设备重入路线回归。|完成且审计通过|72 次工序，1800 次加工|PASS|R/long/comparison.json|
|A06|原有多 OHT 搬运回归|原单批或指定 YAML|原有多 OHT 搬运回归。|完成且审计通过|144 个运输订单完成|PASS|R/long/comparison.json|
|B01|Equipment Fault A + Fault B|暂停于内部运行|Equipment Fault A + Fault B。|互锁独立，错误请求无副作用|暂停且两条独立记录|PASS|fault-results.json|
|B02|先恢复 A，后恢复 B|暂停于内部运行|先恢复 A，后恢复 B。|互锁独立，错误请求无副作用|剩 B 再解除|PASS|fault-results.json|
|B03|先恢复 B，后恢复 A|暂停于内部运行|先恢复 B，后恢复 A。|互锁独立，错误请求无副作用|剩 A 再解除|PASS|fault-results.json|
|B04|重复清除已清除的故障|暂停于内部运行|重复清除已清除的故障。|互锁独立，错误请求无副作用|409|PASS|fault-results.json|
|B05|使用不存在的 FaultId|暂停于内部运行|使用不存在的 FaultId。|互锁独立，错误请求无副作用|409|PASS|fault-results.json|
|B06|使用过期故障版本|暂停于内部运行|使用过期故障版本。|互锁独立，错误请求无副作用|409|PASS|fault-results.json|
|B07|故障恢复期间新增故障|暂停于内部运行|故障恢复期间新增故障。|互锁独立，错误请求无副作用|同因再发生 ID 不同|PASS|fault-results.json|
|B08|Equipment Fault + Chamber Fault|暂停于内部运行|Equipment Fault + Chamber Fault。|互锁独立，错误请求无副作用|叠加本地模式，互锁维持|PASS|results.trx · LocalModeAndChamberInterlockOutliveEquipmentRecovery|
|B09|Equipment Fault + Maintenance|暂停于内部运行|Equipment Fault + Maintenance。|互锁独立，错误请求无副作用|维护关闭前未复工|PASS|fault-results.json|
|B10|Chamber Fault + 通信异常|暂停于内部运行|Chamber Fault + 通信异常。|互锁独立，错误请求无副作用|启动响应超时后腔室中断，结算一次|PASS|R/combination.json|
|B11|两台设备同时发生独立故障|暂停于内部运行|两台设备同时发生独立故障。|互锁独立，错误请求无副作用|etch-a 与 etch-b 分别保留原因|PASS|fault-results.json|
|B12|一台设备故障，另一台设备继续生产|暂停于内部运行|一台设备故障，另一台设备继续生产。|互锁独立，错误请求无副作用|etch-b 故障不阻塞 etch-a|PASS|fault-results.json|
|C01|Robot Transfer 故障|运行至指定阶段|Robot Transfer 故障。|剩余量保留，分支与连续轨迹相同|42 µs 冻结后恢复，日志相同|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C02|BufferIn 故障|运行至指定阶段|BufferIn 故障。|剩余量保留，分支与连续轨迹相同|56 µs 冻结后恢复，日志相同|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C03|PumpDown 故障|运行至指定阶段|PumpDown 故障。|剩余量保留，分支与连续轨迹相同|85 µs 冻结后恢复，日志相同|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C04|Stabilize 故障|运行至指定阶段|Stabilize 故障。|剩余量保留，分支与连续轨迹相同|120 µs 冻结后恢复，日志相同|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C05|Etch 故障|运行至指定阶段|Etch 故障。|剩余量保留，分支与连续轨迹相同|130 µs 冻结后恢复，日志相同|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C06|Purge 故障|运行至指定阶段|Purge 故障。|剩余量保留，分支与连续轨迹相同|165 µs 冻结后恢复，日志相同|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C07|Vent 故障|运行至指定阶段|Vent 故障。|剩余量保留，分支与连续轨迹相同|196 µs 冻结后恢复，日志相同|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C08|BufferOut 故障|运行至指定阶段|BufferOut 故障。|剩余量保留，分支与连续轨迹相同|230 µs 冻结后恢复，日志相同|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C09|Return To FOUP 故障|运行至指定阶段|Return To FOUP 故障。|剩余量保留，分支与连续轨迹相同|240 µs 冻结后恢复，日志相同|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C10|故障发生在操作完成的同一仿真时刻|运行至指定阶段|故障发生在操作完成的同一仿真时刻。|剩余量保留，分支与连续轨迹相同|54 µs 同刻已交付后注入|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C11|故障恢复与旧完成事件同时到达|运行至指定阶段|故障恢复与旧完成事件同时到达。|剩余量保留，分支与连续轨迹相同|旧完成在 54 µs 消费，随后同刻清除|PASS|R/recovery4/frames.json|
|C12|暂停期间执行检查点保存|运行至指定阶段|暂停期间执行检查点保存。|剩余量保留，分支与连续轨迹相同|暂停保存后跨旧完成时刻|PASS|results.trx · InternalFaultFreezesCustodyAndRestoresExactly|
|C13|恢复后重复故障|运行至指定阶段|恢复后重复故障。|剩余量保留，分支与连续轨迹相同|第二原因在解除前重新发生|PASS|fault-results.json|
|D01|同一 Wafer 被两个资源声明占用|已初始化物料与位置|同一 Wafer 被两个资源声明占用。|拒绝非法操作或保持原账本|离线位置与版本负控，未构造双资源声明|PARTIAL PASS|R/recovery4/frames.json|
|D02|同一槽位放置两片 Wafer|已初始化物料与位置|同一槽位放置两片 Wafer。|拒绝非法操作或保持原账本|重复目标被拒|PASS|results.trx · EquipmentTests / Material|
|D03|目标槽位已满|已初始化物料与位置|目标槽位已满。|拒绝非法操作或保持原账本|占用检查拒绝|PASS|results.trx · EquipmentTests / Material|
|D04|已被其他操作预约的资源|已初始化物料与位置|已被其他操作预约的资源。|拒绝非法操作或保持原账本|竞争预约被拒|PASS|results.trx · EquipmentTests / Material|
|D05|Robot 已持有 Wafer|已初始化物料与位置|Robot 已持有 Wafer。|拒绝非法操作或保持原账本|已有任务拒绝第二次请求|PASS|results.trx · EquipmentTests / Material|
|D06|Source 与 Material 实际位置不一致|已初始化物料与位置|Source 与 Material 实际位置不一致。|拒绝非法操作或保持原账本|错误来源拒绝|PASS|results.trx · EquipmentTests / Material|
|D07|目标预约在恢复前失效|已初始化物料与位置|目标预约在恢复前失效。|拒绝非法操作或保持原账本|隔离读取视图 lost-lease 不调度完成，账本不变|PARTIAL PASS|R/supplement2.trx|
|D08|当前 FOUP 已不在原 Load Port|已初始化物料与位置|当前 FOUP 已不在原 Load Port。|拒绝非法操作或保持原账本|隔离读取视图 departed-carrier 不调度完成，账本不变|PARTIAL PASS|R/supplement2.trx|
|D09|Carrier ID Verification 未通过|已初始化物料与位置|Carrier ID Verification 未通过。|拒绝非法操作或保持原账本|身份异常阻塞|PASS|results.trx · EquipmentTests / Material|
|D10|Slot Map Verification 未通过|已初始化物料与位置|Slot Map Verification 未通过。|拒绝非法操作或保持原账本|未核验不能继续|PASS|results.trx · EquipmentTests / Material|
|D11|作业终止时存在在途物料|已初始化物料与位置|作业终止时存在在途物料。|拒绝非法操作或保持原账本|在途终止后保留机械手与预约|PASS|results.trx · AbortCannotSettleOrDisposeInFlightMaterial|
|D12|篡改回放副本中的位置证据|已初始化物料与位置|篡改回放副本中的位置证据。|拒绝非法操作或保持原账本|篡改副本第 89 行拒绝|PASS|R/negative.log|
|E01|Chamber 加工期间 Abort CJ|活动 CJ 或待处置案例|Chamber 加工期间 Abort CJ。|合法持有或仅结算一次|130 µs 无结算|PASS|results.trx · HostBoundaryTests / LiveOperationsTests|
|E02|Robot 搬运期间 Abort CJ|活动 CJ 或待处置案例|Robot 搬运期间 Abort CJ。|合法持有或仅结算一次|42 µs 工程隔离|PASS|results.trx · HostBoundaryTests / LiveOperationsTests|
|E03|部分晶圆加工后 Abort|活动 CJ 或待处置案例|部分晶圆加工后 Abort。|合法持有或仅结算一次|260 µs 中断第二片|PASS|results.trx · HostBoundaryTests / LiveOperationsTests|
|E04|Host 请求响应丢失|活动 CJ 或待处置案例|Host 请求响应丢失。|合法持有或仅结算一次|启动响应丢失后对账|PASS|results.trx · HostBoundaryTests / LiveOperationsTests|
|E05|Completion Report 丢失|活动 CJ 或待处置案例|Completion Report 丢失。|合法持有或仅结算一次|配置监控的单批恢复|PASS|results.trx · HostBoundaryTests / LiveOperationsTests|
|E06|Query Timeout|活动 CJ 或待处置案例|Query Timeout。|合法持有或仅结算一次|超时需新处置|PASS|results.trx · HostBoundaryTests / LiveOperationsTests|
|E07|Duplicate Completion|活动 CJ 或待处置案例|Duplicate Completion。|合法持有或仅结算一次|重复消息回归，未单独证明完工通知重复|PARTIAL PASS|results.trx · HostBoundaryTests / LiveOperationsTests|
|E08|已授权恢复重复提交|活动 CJ 或待处置案例|已授权恢复重复提交。|合法持有或仅结算一次|重复授权未再次执行|PASS|results.trx · HostBoundaryTests / LiveOperationsTests|
|E09|恢复案例发生版本冲突|活动 CJ 或待处置案例|恢复案例发生版本冲突。|合法持有或仅结算一次|旧版本未通过|PASS|results.trx · HostBoundaryTests / LiveOperationsTests|
|E10|物料证据不足时拒绝恢复|活动 CJ 或待处置案例|物料证据不足时拒绝恢复。|合法持有或仅结算一次|终止保留物料，未验证所有拒绝路径|PARTIAL PASS|results.trx · HostBoundaryTests / LiveOperationsTests|
|F01|0.5×|可写会话或对应 CLI|0.5×。|保留提交顺序及制造结果|半速工具场景|PASS|interior.log|
|F02|1×|可写会话或对应 CLI|1×。|保留提交顺序及制造结果|与 Max 等值|PASS|live.log|
|F03|10×|可写会话或对应 CLI|10×。|保留提交顺序及制造结果|与 Max 等值|PASS|live.log|
|F04|Max|可写会话或对应 CLI|Max。|保留提交顺序及制造结果|完成|PASS|live.log|
|F05|单步执行|可写会话或对应 CLI|单步执行。|保留提交顺序及制造结果|单步提交增一|PASS|live.log|
|F06|精确 Run Until|可写会话或对应 CLI|精确 Run Until。|保留提交顺序及制造结果|目标 4 与 85 µs|PASS|live.log|
|F07|暂停后继续|可写会话或对应 CLI|暂停后继续。|保留提交顺序及制造结果|暂停无推进|PASS|live.log|
|F08|保存检查点后恢复|可写会话或对应 CLI|保存检查点后恢复。|保留提交顺序及制造结果|新分支恢复|PASS|live.log|
|F09|Headless CLI|可写会话或对应 CLI|Headless CLI。|保留提交顺序及制造结果|CLI、在线、回放哈希相同|PASS|replay.log|
|F10|浏览器断线与重连|可写会话或对应 CLI|浏览器断线与重连。|保留提交顺序及制造结果|短时断连重连|PASS|network.log|
|F11|历史状态读取|可写会话或对应 CLI|历史状态读取。|保留提交顺序及制造结果|历史不改变实时版本|PASS|live.log|
|F12|浏览器刷新|可写会话或对应 CLI|浏览器刷新。|保留提交顺序及制造结果|重载语言偏好，未覆盖全部会话重开|PARTIAL PASS|language.log|
|F13|多语言切换|可写会话或对应 CLI|多语言切换。|保留提交顺序及制造结果|三语切换|PASS|language.log|
|F14|摄像机操作|可写会话或对应 CLI|摄像机操作。|保留提交顺序及制造结果|俯视切换未改变版本|PASS|R/camera/|
|F15|关闭三维视图后继续运行|可写会话或对应 CLI|关闭三维视图后继续运行。|保留提交顺序及制造结果|退出内部视图继续完成，未完全关闭厂区 3D|PARTIAL PASS|R/camera/|
|G01|打开设备内部视图|浏览器连接 interior|打开设备内部视图。|选中对象、互锁与实际提交一致|真实 canvas 已挂载|PASS|AB/browser.json、BA/browser.json|
|G02|点击机械手|浏览器连接 interior|点击机械手。|选中对象、互锁与实际提交一致|选中 robot-a|PASS|AB/browser.json、BA/browser.json|
|G03|点击 Buffer|浏览器连接 interior|点击 Buffer。|选中对象、互锁与实际提交一致|选中 buf|PASS|AB/browser.json、BA/browser.json|
|G04|点击 Load Lock|浏览器连接 interior|点击 Load Lock。|选中对象、互锁与实际提交一致|选中 ll|PASS|AB/browser.json、BA/browser.json|
|G05|点击 Chamber|浏览器连接 interior|点击 Chamber。|选中对象、互锁与实际提交一致|选中 ch-a|PASS|AB/browser.json、BA/browser.json|
|G06|点击 Wafer|浏览器连接 interior|点击 Wafer。|选中对象、互锁与实际提交一致|选中 wafer-a|PASS|AB/browser.json、BA/browser.json|
|G07|查看当前晶圆唯一位置|浏览器连接 interior|查看当前晶圆唯一位置。|选中对象、互锁与实际提交一致|比对物料与站点投影|PASS|interior.log|
|G08|查看故障列表|浏览器连接 interior|查看故障列表。|选中对象、互锁与实际提交一致|两条活动记录|PASS|AB/browser.json、BA/browser.json|
|G09|注入故障 A 和 B|浏览器连接 interior|注入故障 A 和 B。|选中对象、互锁与实际提交一致|真实提交两条故障|PASS|AB/browser.json、BA/browser.json|
|G10|在 UI 中选择 A 并清除|浏览器连接 interior|在 UI 中选择 A 并清除。|选中对象、互锁与实际提交一致|明确清除 A|PASS|AB/browser.json、BA/browser.json|
|G11|确认 B 仍然存在|浏览器连接 interior|确认 B 仍然存在。|选中对象、互锁与实际提交一致|B 仍在|PASS|AB/browser.json、BA/browser.json|
|G12|确认设备尚不能恢复|浏览器连接 interior|确认设备尚不能恢复。|选中对象、互锁与实际提交一致|Stage 仍暂停|PASS|AB/browser.json、BA/browser.json|
|G13|清除 B|浏览器连接 interior|清除 B。|选中对象、互锁与实际提交一致|解除 B|PASS|AB/browser.json、BA/browser.json|
|G14|执行允许的恢复操作|浏览器连接 interior|执行允许的恢复操作。|选中对象、互锁与实际提交一致|门禁许可后 Resume|PASS|AB/browser.json、BA/browser.json|
|G15|验证生产完成|浏览器连接 interior|验证生产完成。|选中对象、互锁与实际提交一致|两片完成|PASS|AB/browser.json、BA/browser.json|
|G16|跳转至故障发生前一提交|浏览器连接 interior|跳转至故障发生前一提交。|选中对象、互锁与实际提交一致|定位首个故障前一提交|PASS|AB/browser.json、BA/browser.json|
|G17|跳转至故障发生后一提交|浏览器连接 interior|跳转至故障发生后一提交。|选中对象、互锁与实际提交一致|定位后一提交|PASS|AB/browser.json、BA/browser.json|
|G18|返回实时状态|浏览器连接 interior|返回实时状态。|选中对象、互锁与实际提交一致|返回后版本不变|PASS|AB/browser.json、BA/browser.json|
|G19|检查中文、英文、日文|浏览器连接 interior|检查中文、英文、日文。|选中对象、互锁与实际提交一致|三语切换和持久化|PASS|language.log|
|G20|验证不同分辨率布局|浏览器连接 interior|验证不同分辨率布局。|选中对象、互锁与实际提交一致|三种分辨率交互完成，未全量验证遮挡|PARTIAL PASS|R/studio/|
|G21|检查浏览器 Console Error|浏览器连接 interior|检查浏览器 Console Error。|选中对象、互锁与实际提交一致|故障脚本无 console error|PASS|AB/browser.json、BA/browser.json|
|G22|检查真实三维对象与物料投影的一致性|浏览器连接 interior|检查真实三维对象与物料投影的一致性。|选中对象、互锁与实际提交一致|站点和时钟已比对，未逐网格验证|PARTIAL PASS|interior.log|
