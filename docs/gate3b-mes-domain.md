# FabTwin Gate 3B MES 领域

MES 管理 Lot 身份、产品、路线版本、生产状态及工序访问。Lot 记录计划中的 Carrier 和固定 Wafer 成员，Material 维护实际位置、保管权和预约。

准入要求唯一 Lot 和载具、产品适用的现有路线版本、合法源位、没有活动载具预约以及精确一致的 FOUP 成员。已准入 Lot 在配置的虚拟时刻投片。版本不符的命令、过早或重复投片、终态重新投片均被拒绝。

Hold 保留信号和此前的合法状态。取消须确认载具处于登记的源位且没有载具预约。取消完成后 Lot 进入终态，后续投片计时无法改变其状态。

领域入口为 [MesModule](../src/FabTwin.Cim/Mes/MesModule.cs)，生命周期测试见 [MesLifecycleTests](../tests/FabTwin.Tests/Cim/MesLifecycleTests.cs)。
