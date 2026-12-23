# 渲染一致性

```mermaid
flowchart LR
 State[提交 N] --> Locations[Material 位置]
 State --> Action[Robot 或 Stage 时钟]
 Locations --> Project[toolStations]
 Action --> Project
 Project --> Pose[transferPose 解析运动学]
 Pose --> Canvas[Three.js]
 Project --> Details[槽位与明细]
```

机械手上的晶圆必须有同 ID 的物料证据。无法解析两端时隐藏推测的持片几何，工程检查应以 Material 为准。抽象连杆位置和标注不具备尺寸校准。采样动作由提交时间定位，时间推进和完成全由仿真内核负责。历史、断线或暂停不推进实时动画。相机、语言和选中对象属于显示层。验收使用 gate3d.mjs 的视口、阶段、暂停检查与 fault-center.mjs 的交互。未对 GPU 每个网格执行视觉定位或几何碰撞验证。
