## 3.9.0 更新

### 小黄鸭 LSFG 4.0 参数支持

- 新增并默认 `LSFG 4.0`（`LSFG4`）帧生成算法选项，修复此前读取到 `LSFG 4.x` 配置时会被回退为 `LSFG 3.1` 的问题。
- 同步兼容读写 `LSFG4Mode1` / `LSFG3Mode1` / `LSFG4Mode` / `LSFG3Mode`、`LSFG4Multiplier` / `LSFG3Multiplier`、`LSFG4Target` / `LSFG3Target` 与 `LSFGResolutionScale` / `LSFGFlowScale` 等节点，并在写回时保留原有节点名及 `FIXED` / `ADAPTIVE` 大小写格式。
- 小黄鸭组件设置页与画面卡片内置的小黄鸭独立设置子页均已同步更新至 `LSFG 4.0`。

### 游戏库卡片开关手柄适配

- 将 `ToggleSwitch` 纳入详情页手柄焦点导航收集、底部操作提示（「切换」）与 `A` 键切换逻辑。
- 修复画面卡片内的「自动 HDR」「小黄鸭软件」两个开关以及小黄鸭设置子页内全部开关无法用手柄选中与触发的问题。

[查看完整提交记录](https://github.com/Mr-zhoujiacheng/GameLocker/compare/v3.8.9...v3.9.0)
