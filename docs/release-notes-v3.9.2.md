## 3.9.2 更新

### 掌机与平台 CPU 功耗控制全面修复（含微星 Claw 8 AI+ 258V）

- 新增微星 Claw 全系列（Claw 8 AI+ / 7 AI+ A2VM 258V、A1M、8 EX CG3EM、A8 BZ2EM）WMI / EC 原生功耗与档位控制通道，解决 25W / 30W 高功耗档位被机身 EC 上限压住（仅 17W 以下生效）的问题。
- 新增 Intel 官方 IPF（`ipfipc.dll`）提权 IPC 通道，同步下发 MCHBAR MMIO 功耗限制并保持与 MSR / EC 协同，改善 Intel Core Ultra（Meteor Lake / Lunar Lake / Arrow Lake）等平台高 TDP 下的功耗匹配精度。
- 同步排查并优化 AMD（Ryzen SMU / PawnIO）、自动重应用与性能方案联动链路，修复低功耗下长时/短时/瞬时限值同步与重启恢复一致性问题。

### 磁贴抽屉体验与低延迟 WASAPI 音效升级

- 磁贴抽屉扇形卡牌与展开大卡支持按窗口视口自适应缩放（侧边栏窄窗口自动按比例缩小），并新增平滑弹出与收起动画。
- 精简抽屉与编排模式的手柄底部提示条文案，避免窄窗口下提示条过长或拥挤。
- 重构 UI 操作音效为原生 WASAPI 事件驱动混音（兼容回退 waveOut）并在启动时预热，大幅降低按键音效延迟；修正多处页面重复或误用的音效类型，并为全屏模式「开始游戏」新增专属启动音效。

### OptiScaler 多版本注入与 FSR4 切换修复

- 支持 OptiScaler 多版本并存与自由切换：线上渠道（正式版 / 测试版 / 中文版）已缓存版本离线直取且自动合并至版本列表；本地包渠道支持同时存放、导入并选择多个 `.zip / .7z / .rar` 或已解压目录，各自独立缓存互不覆盖。
- 切换 OptiScaler 版本或重新注入前自动干净还原旧版注入文件，彻底避免旧代理 DLL / v10 子目录残留冲突，并完整保护原始游戏备份文件。
- 修复游戏运行中非 v0.9.5 版本无法正常同步超分选择的问题，改为清晰回显 INI 配置并联动「重启生效」。
- 修复 FSR4 在软件内切换失败的问题：统一写入 OptiScaler 实际生效的 `Fsr4Update=true`、`Fsr4ForceEnableInt8`（适配 Intel XMX / INT8 / RDNA2 / Lite / FP8）及 `UpscalerIndex`，精准区分内置多模型与独立附加模型，并在游戏库 Opti 卡片与设置页新增一键「立即部署 FSR4 模型」。

[查看完整提交记录](https://github.com/Mr-zhoujiacheng/GameLocker/compare/v3.9.1...v3.9.2)
