# 09　产品定位与公开资料对标

查阅日期为 2026-12-12。以下是公开功能、案例和培训范围的比较，不推断商业系统的内部算法、吞吐、合规认证或采购成本。厂商自述不足以证明部署效果。

|对象与公开证据|可借鉴能力|落到 FabTwin 的最小验收|
|---|---|---|
|[Siemens Tecnomatix Plant Simulation](https://www.siemens.com/en-us/products/tecnomatix/plant-simulation-software/) 介绍物料流与吞吐分析|用实验解释系统瓶颈|只改一条路径或一个容量，报告等待、周期、利用率和原因分解|
|[Siemens 半导体行业方向](https://www.siemens.com/en-us/industries/semiconductors/) 与上述仿真产品|半导体应用应体现设备族、批处理及自动搬运|未核实名为 Plant Simulation Semiconductor Applications 的独立版本、库清单与授权范围。暂按应用方向比较，不宣称自带特定 Fab 对象|
|[FlexSim Experiment Jobs](https://docs.flexsim.com/en/24.2/GettingData/AdvancedDataGathering/RunningJobs/RunningJobs.html) 明确区分场景和重复次数|分开确定性回归和统计实验|每次输出配置、种子、预热窗和终止条件。无随机消费者的重复不能标为独立统计样本|
|[AnyLogic 高混低量 ASIC Fab 案例](https://www.anylogic.com/resources/articles/a-detailed-model-for-a-high-mix-low-volume-asic-fab/)|以具体生产问题限定模型|加入两种产品竞争同一设备的基线和反事实，说明哪些结果随产品组合改变。案例不代表通用内置半导体库|
|[NVIDIA Omniverse OpenUSD 指南](https://docs.omniverse.nvidia.com/vfi/latest/guide/open-usd.html)|场景表达和资产交换|先给设备、端口、轨道稳定 ID、坐标系和尺度元数据。保留 Three.js，资产交换成为真实需求后再接 USD|
|[Applied Materials SmartFactory](https://appliedsmartfactory.com/productivity-solutions/real-time-scheduling-reporting/) 描述规则派工与报告|把选择与拒绝理由一起交付|既能查为何选择 A，也能查 B 当时缺哪项资格，策略版本可重放|
|[Siemens Opcenter Execution Semiconductor](https://www.siemens.com/et-ee/products/opcenter/execution/semiconductor/) 介绍片级谱系、派工与配方控制|CIM/MES 的追溯和偏差处置|以一片为入口，追到容器、腔、访问、配方版本、作业、异常与处置|
|[Daifuku 半导体搬运展示](https://www.daifuku.com/jp/solution/events/2026/1120_01/) 与 [SEMI E84](https://store-us.semi.org/products/e08400-semi-e84-specification-for-enhanced-carrier-handoff-parallel-i-o-interface)|区分 OHT 系统展示和交接接口验证|前者含后工程实例，不用其反推前道 300 mm 参数。用 Stocker 满载、交接异常与载货恢复检验 AMHS|
|[Cimetrix 培训目录](https://www.cimetrix.com/Training) 明列 EquipmentTest 与 SECS/GEM、GEM300 测试|设备模拟器和 EAP 必须能互换对端|选一条经授权核验的事务，双向记录原始证据与设备、Host 状态差异，加入超时和重复输入|

**建议定位** 为开源半导体自动化行为实验台。第一组示范应让工程师从延迟回执定位到真实已加工片，从交通阻塞查到持有资源的订单，从派工候选查到拒绝原因。用同一运行标识联查命令、物理事实、Host 所知、可复现实验和场景位置。这是现有模块间最有价值的组合。

不投入通用建模 IDE、全厂 CAD、全套生产 MES、渲染引擎迁移、整套 APC 或未验证的产能预测。先以小而可证伪的反例建立可信度。
