# 六批回归

原 six 场景，运行 f2988f613fcc4f42a407186b71e86fc3。S/six.log、terminal.log、replaySix.log、compareSix.log 及 long/{six,terminal,comparison,timings}.json。

6 批完成，150 片，72/72 次访问，1800 次关联加工，WIP、Hold、失败和取消均为 0。末批完成 4685 µs。30874 次提交，359113697 字节，日志 SHA-256 为 58de8a377ce3ee0cd099f0f92fbfaa5513d73dd1c2e67c144ef52fd48cf43e50。在线与独立回放状态哈希均为 319a3c87c1c317c23faf0d26e8febfc8d0c3b164a7848a2e33dfca3ef36d3bce。两侧审计通过，领域指标相等。终态检查覆盖槽位、作业、设备、运输和预约。

本项覆盖既有制造路径。没有验证六批同时在真空集群内并行，也未运行 RC02-013 的性能关闭实验。
