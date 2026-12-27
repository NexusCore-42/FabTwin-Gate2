# Gate 5B · 单片刻蚀控制

> 下文为历史验收记录。当前工作树的规则、测试数及证据见[审查修复与验收](review-fixes.md)。

开发验收 PASS WITH KNOWN LIMITATIONS，等待用户验收。打开 [Live Studio](http://127.0.0.1:17761/live)，创建过程控制实验室，选择 Auto，点击过程控制和启动。

- Process Control Lab 将冻结配方 ETCH-R1 v2、单片加工、四路采样、独立量测、I-MR 判异、受限 RF 补偿关联到同一作业。Compare 使用独立的预置漂移场景。
- FDC Fault Lab 从采样检测异常，严重异常可阻止下一片。人工复核后通过 MES 解除。Host 可在本机查询和接收事件。
- 本轮支持一个设备、腔室、配方版本及单变量控制上下文。参数、时间和扰动均为合成假设。规格合格率只统计有效量测。统计偏移仍存在。未验证真实设备、量产能力或 SEMI 合规性。

[原理](01_PROCESS_MODEL.md) · [操作指南](02_USER_GUIDE.md) · [验收](03_ACCEPTANCE.md) · [数据](acceptance.json)
