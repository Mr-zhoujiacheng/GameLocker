## 4.0.3 更新

### 游戏内呼出卡包深度流畅度优化

- **消除游戏内抢焦首帧 `140ms+` 卡顿**：重排 `WindowFocusService.ForceForeground` 抢焦优先级，优先使用 `<1ms` 非阻塞 `SwitchToThisWindow`，避免高负载 3D 游戏下先被 `AttachThreadInput` 与跨进程提权 IPC 阻塞；同时在入场动画期间禁止阻塞式提权等待，落地后再补强兜底。
- **游戏内改用 GPU 合成线程入场动画 + 暂停实时亚克力模糊**：在 3D 游戏上方呼出卡包时，窗口一次落位并由 DWM 独立 GPU 合成线程执行 `150ms` 平移淡入，彻底消除逐帧 `SetWindowPos` 对 MPO / Independent Flip 的打断；同步在游戏内暂停实时亚克力多遍高斯模糊（退回桌面自动恢复玻璃质感），收起卡包立即干脆隐藏返还游戏帧率。
- **延后呼出首帧重型硬件探测与轮询**：呼出动画期间延后性能卡片硬件读取（Intel IGCL / 功耗 / 遥测）、显示/Opti/MOD 卡片激活以及运行态轮询，待 `150ms` 动画落定后由 `CompleteSummonWork()` 统一激活，避免首帧与游戏抢占显卡驱动锁及触发 XAML 重排。
- **消除重复进程/窗口扫描**：复用自动暂停阶段已识别的 `GameId` 与联机状态判定，避免全屏模式及卡包打开时重复遍历全部窗口与进程。

[查看完整提交记录](https://github.com/Mr-zhoujiacheng/GameLocker/compare/v4.0.2...v4.0.3)
