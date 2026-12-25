## 4.0.5 更新

### 修复游戏内呼出卡包左偏裁切与画面发暗问题

- **修复窗口激活回调绕过 GPU 入场动画**：统一 `MainWindow.Activated` 与 `ShowFromTrayCore` 的动画派发逻辑（`StartPendingSummonAnimation`），彻底解决游戏内呼出卡包时内容停留在入场起点（左偏 32px 裁切文字、`Opacity = 0.25` 整页发暗）的问题，并在动画停止与 `OnSummonDone` 处新增视觉变换与透明度归零兜底。
- **恢复游戏内卡包磨砂玻璃质感**：仅在 `150ms` 入场动画期间暂停实时亚克力模糊以保帧率，动画落定后自动恢复原本的透明磨砂效果。

[查看完整提交记录](https://github.com/Mr-zhoujiacheng/GameLocker/compare/v4.0.4...v4.0.5)
