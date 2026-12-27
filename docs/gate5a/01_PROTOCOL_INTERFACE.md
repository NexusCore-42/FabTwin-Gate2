# FabTwin ETCH-A · 设备接口说明 5A

## 连接与权限

仅 127.0.0.1，默认 TCP 5000，设备 Passive，Host Active。仅显式启动端点时监听。数据 Session ID 1，控制头 0xffff，PType 0，四字节大端长度不含自身，后接十字节头。支持 Select 1/2、Linktest 5/6、Separate 9、有限 Reject 7。单端点一次服务一个连接，其他连接可能留在 TCP 等待队列。断开后 Host 主动重连，重新 Select、S1F13、S1F17。不自动重发断线期间事件。重新查询状态后再决定是否发命令。

本地设置为真实时间 T3 5 s、T7 10 s、首字节后整帧接收上限 5 s、发送上限 5 s。整帧限制仅近似 T8。Host 串行请求等待 6 s，未实现完整 T5/T6 自动重连策略。帧长 10–65536 字节，树深上限 12、总项数 1024、发送队列 128、待应答 64。超限可拒绝或断开。T3 从入队开始，每约 200 ms 清理。连接代次、System Bytes、Stream、预期 Function、W 和 ACK 格式共同限定设备发起的事务。监控按连接和 System Bytes 辅助定位，复用 ID 时需核对方向及功能号。

## 消息

H 为 Host，E 为 Equipment。表中第一条为 W=1，响应 W=0，复制主报文 System Bytes。均为本地实现范围。

|主 / 次|方向|请求与结果|
|---|---|---|
|S1F1 / F2|H→E|无体，返回 L[A FABTWIN,A 5A]|
|S1F13 / F14|H→E|空 L，返回 L[B 0,L[型号,版本]]，进入通信|
|S1F15 / F16|H→E|无体，退出 Online，B 0|
|S1F17 / F18|H→E|无体，B 0 成功、1 未通信、2 已在线|
|S1F3 / F4|H→E|L[U2 或 U4 单值]，空 L 查全部，最多 64 项。按顺序返回 L[A…]，未知项返回空 L|
|S1F11 / F12|H→E|同上，返回 L[L[U4 ID,A 名称,A 单位]…]，未知项名称为空|
|S2F41 / F42|H→E|L[A RCMD,L[参数…]]，返回 L[B HCACK,L[参数错误…]]|
|S5F1 / F2|E→H|L[B ALCD,U4 ALID,A ALTX]，应答 B 0|
|S6F11 / F12|E→H|固定报告，见下。应答 B 0|
|S7F19 / F20|H→E|无体，返回可用 PPID 的 L[A…]|
|S7F5 / F6|H→E|A PPID，返回 L[A PPID,B 内容]。不可用时空 L|

非法设备号、未知功能和部分参数错误使用无 W 的 S9F1、F5、F7，载荷为原头 B[10]。畸形帧可直接断开。未承诺完整 S9 错误分类。S1F13 后即允许只读查询及固定事件报告。Offline 禁止 RCMD，不清除物理状态。Local / Remote 复用 EquipmentControl 和已有设备互锁。Online 不会覆盖 Local。

## SVID

所有值为 A，未知现场值为空串。一次查询读取同一会话锁下的已提交状态。1014 未配置，不伪造压力。

|SVID|名称|来源与单位|
|---|---|---|
|1001|EquipmentID|实验设备 etch-a|
|1002|CommunicationState|GEM 通信|
|1003|ControlState|Online 与设备控制组合|
|1004|ProcessingState|腔室加工状态，有故障时 Fault|
|1005 / 1006|RecipeID / RecipeRevision|活动 PJ 与快照|
|1007|LotID|MES Visit|
|1008|CarrierID|Material 的当前设备端口|
|1009|WaferID|Material 的当前腔室位置|
|1010|ChamberID|设备定义|
|1011|ProcessedWaferCount|设备作业已加工片数，片|
|1012|AlarmCount|设备与腔室活动故障数，个|
|1013|SimulationTime|内核时钟，µs|
|1015 / 1016|ProcessJobID / ControlJobID|活动作业|

## 固定报告及报警

S6F11 为 L[U4 DATAID,U4 CEID,L[L[U4 1,L[十个 A]]]]。DATAID 取提交号低 32 位。十项依次为设备、原因、仿真微秒、Lot、端口 Carrier、腔室 Wafer、配方、版本、PJ、CJ。2201 的原因是 `ProcessJobCreated/<PJ ID>`，使用本次提交新增的作业。2303 的原因是 `RobotWaferTransferCompleted/<Wafer ID>`，取自已完成的搬运事实。归槽后的腔室 Wafer 和尚未激活的 PJ 字段仍为空。完工后活动字段可能为空，原因中附作业 ID。通信上线与下线记录当时的提交位置，不是制造状态提交。

|CEID|触发|
|---|---|
|2001 / 2002 / 2003|Online / Offline / 设备控制变化|
|2101 / 2102 / 2103|端口到达 / 移出 / 授权访问|
|2201 / 2202 / 2203|PJ 创建 / CJ 启动 / 快照绑定|
|2301 / 2302 / 2303|开始加工 / 加工完成 / 晶圆搬运完成|
|2310 / 2311|腔室工作暂停 / 恢复|
|2402 / 2403|PJ / CJ 完成|
|2501 / 2502|故障置位 / 解除|
|2601|版本停用|

ALID 3001 设备、3002 腔室。每类从无故障到有故障上报 0x85，最后故障解除上报 0x05。S5F2 只确认接收。操作员确认与清除分别提交，使用真实故障 ID、版本、原因及确认。3002 未单独对线验证。

## RCMD 与配方

PAUSE 与 RESUME 无必填参数，可带一个 L[A EQID,A etch-a]。需要已选择、已通信、OnlineRemote、无故障、活动 CJ、匹配操作和可用腔室。只支持 Protocol Lab 普通加工。PAUSE 记录剩余微秒并使旧结束事件失效，RESUME 仅恢复操作暂停，不能清除故障。HCACK 0 表示命令已成功提交，1 不支持，2 状态不允许，3 参数错误。CPACK 1 名称、2 值、3 类型错误。相同连接缓存最近 256 个 RCMD，完全相同的重传复用应答，复用 ID 改参数拒绝。跨连接没有永久去重保证。

PPID 为 ID@十进制版本，例如 ETCH-R1@2。内容为规范化 UTF-8 JSON，含 body、digest、approved。只返回当前设备已批准且未停用的条目。读取不更改版本。加工中停用不改变冻结快照。

## 参考范围

核对了 [Secs4Net](https://github.com/mkjeff/secs4net)、[公开 HSMS 头示例](https://secsgem.readthedocs.io/en/latest/hsms/messages.html)、[S1F14](https://secsgem.readthedocs.io/en/latest/_modules/secsgem/secs/functions/s01f14.html)、[S2F42](https://secsgem.readthedocs.io/en/latest/_modules/secsgem/secs/functions/s02f42.html) 等公开资料。消息结构参考公开实现。ID、状态规则、确认码使用范围、报告字段和参数均按 FabTwin 本地接口解释。未核验具体 SEMI 受控版本，不声称符合 E5、E30、E37 或 E37.1 全部要求。
