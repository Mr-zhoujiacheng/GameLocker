## 4.0.4 更新

### 修复全屏模式切游戏开卡包与关闭游戏闪退崩溃

- **修复复用性能控件二次挂接触发 `COMException (0x800F1000)` 与 `CoreMessagingXP.dll` (`0xc000027b`) 闪退**：显式追踪性能控件宿主容器并在 `RefreshDetailContent` / `FinalizeClearDetailContent` / `TrimParkedResources` / 页面卸载释放 `section.View.Content` 前主动安全摘除，同时在 `BuildPerformanceCard` 内增加异常自动重建兜底，彻底解决全屏模式下切换不同游戏打开卡包及关闭运行中游戏时闪退的问题。
- **完善呼出首帧延迟激活与后台刷新容错**：`BuildPerformanceCard` 现已遵循 `_deferSummonWork` 延后首帧硬件读取（消除呼出瞬间残余的 Intel IGCL 同步查询）；同时为后台卡片预热与游玩时长异步刷新补齐异常捕获，避免异步队列未捕获异常导致进程崩溃。

[查看完整提交记录](https://github.com/Mr-zhoujiacheng/GameLocker/compare/v4.0.3...v4.0.4)
