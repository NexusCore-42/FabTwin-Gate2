# 工程工作台

```mermaid
flowchart LR
 Workspace --> Tree
 Workspace --> Scene
 Workspace --> Inspector
 Workspace --> Timeline
 Timeline --> Evidence
 Evidence --> Commit
 Evidence --> JobTransitions
 Evidence --> Transactions
 Evidence --> Faults
```

搜索晶圆，打开 State transitions，选一条移动记录。设备、载具和晶圆定位使用同一提交游标。选择 Evidence monitor 可检查原因、关联 ID、通信响应和作业迁移。故障列表基于事实类别或拒绝结果筛选，尚无完整跨模块处置卷宗。

```mermaid
flowchart LR
 TimeSeek --> LastCommitAtTime
 ExactCommit --> Cursor
 LastCommitAtTime --> Cursor
 Cursor --> BinarySearch
 BinarySearch --> Frame
 Frame --> Inspector
 Frame --> Scene
 Frame --> Timeline
```

1× 每秒推进 100 虚拟微秒。控制条支持倒带、暂停、恢复、变速、按时间及按提交跳转。提交是最小可见原子边界。轨段内插值只改变显示位置。实时制造入口禁用。
