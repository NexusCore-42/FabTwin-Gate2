# 05 浏览器、跨设备场景和布局

frontend/scripts/cross-tool.mjs 在真实浏览器读取 canvas 上的 inspectWaferScene，通过生成的 Mesh 与同提交的权威位置对照。核对 session、run、scenario、提交、晶圆 ID、所属资源、槽号、可见性、唯一性、对象 UUID、父节点存在和有限世界坐标。没有把截图或 DOM 标签当成 Mesh 证明。检查有限坐标不等同于机械定位精度标定。

|场景|操作|证据|
|---|---|---|
|内部转运|etch-a → 空 etch-b → etch-a。#97 持片，#161 加工，#244 第二片搬运，第一片已归槽|S/crossTool.log、S/cross/views.json|
|双设备生产|#200 在 etch-b/ch-b 看到 wafer-b，#258 已离开，历史回到 #200 仍能找到原 Mesh|S/cross/mixed.png、S/cross/views.json|
|断点与历史|恢复使用新会话身份，原历史和新帧分别核对，历史操作未改变实时 revision|S/isolation.log、S/crossTool.log|
|长文本|独立场景副本仅延长设备 ID，真实注入长原因，定位故障历史、返回实时、输入长恢复理由、确认和清除|g20-3.log、g20-3 下 dialog、history、ack-fault、clear-fault 截图|

G20 补测使用 1280×720 中文、1440×900 日文、1600×1000 英文、1920×1080 中文。全部通过实际点击。另有 layout/layout.json 的三语四尺寸长原因横向溢出检查，其中 1600 尺寸为 900 高。没有声称所有语言、分辨率与文本长度的笛卡尔积均通过。

首次补测在清除后查时间滑块，第二次查已离开的活动行，均超时，见 g20.log 和 g20-2.log。第三次先定位再返回实时清除。早期 cross 探针调整了元素定位与恢复后新会话 ID 的断言。保留失败日志，没有改动冻结构建。
