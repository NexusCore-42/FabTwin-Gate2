# 工程工作台

```mermaid
flowchart TD
 Intent[工作台命令] --> CLI[LiveOperations]
 CLI --> Kernel
 Kernel --> Equipment
 Equipment -->|物料转移| Material
 Equipment -->|故障和运动事实| Reducer
 Reducer --> State
 Material --> State
 State --> Audit
 State --> API[Frame 和历史检查]
 API --> Project
 Project --> Inspector
 Project --> FaultCenter
 Project --> Scene
```

设备资源键由设备与模块 ID 组成。Inspector 逐槽展示物料、预约、对应传输、剩余时间与作业证据。Incidents 使用同步状态中的故障实例，独立于最近 60 条日志。搜索匹配结构化记录的文字。故障按钮按版本提交，不提供清除全部。历史回退期间只显示检索状态，返回实时后才可操作。

范围限制见 13。旧快捷操作限单一原因，批次追踪应从故障记录中的 CJ、Wafer 和命令关联进一步核查。英文、简中、日文语言包保留，底层事实名及部分工程字段仍显示原文。
