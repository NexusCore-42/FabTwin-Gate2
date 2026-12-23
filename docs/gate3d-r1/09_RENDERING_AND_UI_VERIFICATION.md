# 09 浏览器和物理投影

真实 Chromium 浏览器通过 CDP 访问 7471。ToolInterior 的只读 inspectWaferScene 从实际 Mesh 读取 UUID、父组、可见性、世界变换及叉臂四元数，并返回会话、情景、设备和提交。返回的是值拷贝，无命令通道。资源和槽位来自建模关联。可见性是对象开关，未进行逐像素遮挡分析。

gate3d.mjs 在 1280×720 检查 42、56、85、120、140、165、196、230、260 µs。两片唯一，FOUP 由 Carrier 关联实际端口，其他位置核对 Material 的 position、slot。持片时用叉臂中心、方向和腕距 1.02−0.66、垂向差 0.028 独立重建片心，误差小于 1e−6 场景单位。最初错误地假定端口带设备前缀及片心位于叉臂中点，失败记录 interior.log、interior2.log 保留。最终见 interior3/checks.json 及九帧 PNG。

Fault Center 在 1600×1000 执行 A1 确认、清除、A2 新签字、B 共存、历史前后跳转与页面刷新，按 AB 和 BA 顺序恢复并完成。过期签字不会保留在新行，旧请求重发另由 HTTP 测试覆盖。scene-isolation.mjs 验证 42 µs 设备故障停驻、刷新、保存恢复后二次刷新、解锁推进及会话切换。初次等待返回 DOM 对象导致超时，改为布尔值。isolation2/modes.json 中正常、关闭内部视图、卸载场景和断开浏览器的四次独立日志与 CLI 完全相同。SHA-256 为 61c64a367001ea2dfdac4a7637b8d1d56478cf7f57269a80196102e5bfb7b111。

live-browser 覆盖 1440×900、1920×1080、2560×1440。live-language 验证中日英和视口保留，live-network 验证重连。未逐分辨率穷举长文本、全部弹窗遮挡和跨设备机械手切换，服务端原始英文异常仍可能显示。
