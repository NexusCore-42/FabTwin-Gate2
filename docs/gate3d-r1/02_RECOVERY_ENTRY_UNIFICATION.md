# 02 恢复边界

LiveSession.Apply 对人工决策要求布尔 true、操作者和理由，检查运行标识、revision 和命令复用。LiveOperations 将 ack-fault、clear-fault、equipment-recover、chamber-recover 解析为带实例的决策。旧入口曾只按原因匹配，现仍可调用，但不再允许仅凭原因恢复。客户端从 Fault Center 选择活动实例，改版或切换实例即重置签字输入。

Equipment/FaultPolicy.ValidDecision 再验来源 studio/操作者、目标设备、腔室、实例、版本、原因、有效性和确认。EquipmentResources 在最后一项互锁解除前，对候选设备状态调用 RecoveryBlock。失败不能提交物料或运动变化。其他故障未清时可记录单项处置，继续保持暂停。生产模式内置场景允许 gate3b-scenario 或具因果来源的 engineering-scenario 按原策略处置，HTTP 不提供来源选择器。

controls.jsonl 是本地操作证据。操作者为本地标签，未引入登录鉴权或签名。MCS、载货车和 MES 案例的授权语义仍独立。
