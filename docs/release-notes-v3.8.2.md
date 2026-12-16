## 3.8.2 更新

### Xbox 大屏幕模式

- 修复首页加载、左右切换封面和浏览“全部游戏”时，卡片动画冲突引发的报错或闪退。
- 开启运行日志后，导出文件会包含大屏主页加载结果和相关异常调用栈。

### 掌机背键映射

- 修正微星 Claw 的背键标注，左侧为 M2，右侧为 M1。新增手柄键盘接口识别，支持查询部分 XInput 固件的单键配置，保留原有左右位置和手动校准。
- 增加拯救者 Legion Go、Go 2、Go S、GPD Win 5 和部分一号本机型的背键按下及松开识别。Go S 使用双背键布局。
- 改进 ROG Ally 系列、GPD、AYANEO 部分机型的键盘信号识别，减少模式切换误触。修复校准后立即保存可能导致监听中断，以及快速连按时按键状态错乱的问题。

### 微星 Claw 使用提示

如果背键没有独立输出，可先退出 Game Locker，在 MSI Center M 中将左背键 M2、右背键 M1 分别设为单键 `[` 和 `]`，然后重新打开 Game Locker 并启用映射。按旧标注反向校准过的用户请先清除对应校准。软件不会自动改写手柄固件，识别能力取决于具体机型、固件和控制模式。

[掌机背键设置与排查](https://github.com/Mr-zhoujiacheng/GameLocker/blob/v3.8.2/docs/handheld-back-buttons.md) · [查看完整提交记录](https://github.com/Mr-zhoujiacheng/GameLocker/compare/v3.8.1...v3.8.2)
