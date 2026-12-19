# 掌机背键排查与协议依据

## 自动接管与自动恢复（全掌机统一流程）

只要开启包含背键的映射（游戏卡包「本次启用 / 前台自动」、首页手柄映射组件开启，或点击「按手柄选键」录入来源），若当前掌机背键无法直接识别独立信号，GameLocker 会自动接管并在关闭映射或退出软件时自动恢复原厂设置，无需手动点击接管或恢复：

1. **微星 Claw（A1M / Claw 7 AI+ / Claw 8 AI+ A2VM 等已核实固件）**：面向屏幕握持时左手为 **M2**、右手为 **M1**。开启映射时自动查询两个背键槽和 M 键模式；若已配置为两个独立单键则直接识别，若处于组合模式/禁用/未设独立键则自动备份原配置到 `%LOCALAPPDATA%\GameLocker\Claw-*.bak` 并切换为独立宏键（左 M2=`[`、右 M1=`]`）。关闭映射或退出软件时自动恢复原槽位与 M 键模式并清理备份。
2. **ROG Ally / Ally X**：若未观测到原生独立键输出，开启映射时通过 `0B05:1ABE / 1B4C`（`0xFF31` / `0x5A`）自动将 M2/M1 接管为 `F17` / `F18` 并由键盘钩子拦截原键；关闭映射或退出软件时自动恢复默认 `KB_M2 / KB_M1` 行为。
3. **一号本（OneXPlayer）**：存在 `1A86:FE00` HID 通道时，开启映射自动发送 `0xB2` 接管命令接收独立背键状态帧，关闭映射或退出软件自动恢复原厂模式。
4. **拯救者 Legion Go / Go 2 / Go S、GPD、AYANEO**：开启映射自动启用对应的 Raw Input HID / 固件键盘监听与非打字功能键拦截，关闭映射自动释放并恢复原厂快捷键行为。
5. **异常退出兜底**：若软件异常中断导致接管状态残留，下次启动且无活跃背键映射时会自动检测残留备份/标记并恢复；休眠唤醒后若映射仍开启也会自动重连。

若遇到未覆盖的新固件或第三方手柄，仍可在映射编辑页使用「校准物理背键」手动绑定。

[MSI 官方按键配置入口](https://www.msi.com/faq/faq-10730) · [InputPlumber A2VM 设备配置](https://github.com/ShadowBlip/InputPlumber/blob/main/rootfs/usr/share/inputplumber/devices/50-msi_claw8_a2vm.yaml) · [M1/M2 对照表](https://github.com/ShadowBlip/InputPlumber/blob/main/rootfs/usr/share/inputplumber/capability_maps/msiclaw_type1.yaml)

### 地址怎么来的

* WMI 事件 0x29、0x58 用于正面按键。背键的设备身份、手柄配置地址、实际按下时的键值分属三个层次。CPU 型号不能确定手柄固件版本。
* [Linux hid-msi 驱动](https://github.com/torvalds/linux/blob/master/drivers/hid/hid-msi.c) 的 claw_features_supported 按 USB bcdDevice 区分固件。对 0x0217 起的 2xx 固件，M1、M2 的配置槽地址分别为 0x00BB、0x0164。GameLocker 通过 0DB0:1901、用法页 FFA0、用法 0001 查询模式和配置。自动识别只发送查询命令 0x26 和 0x04，校验回包类型、配置号和大端地址。手动写入需另行确认，会重新校验设备与原设置，再按需切换 M 键功能（0x24）、写入（0x21）、核对后保存到 ROM（0x22）并回读。失败时尝试恢复原配置。
* [Handheld Companion 的 Windows 实现](https://github.com/Valkirie/HandheldCompanion/blob/main/HandheldCompanion/Devices/MSI/ClawA1M.cs) 区分 XInput 与 DInput 配置偏移。遇到旧固件、地址不确定、设备占用或查询超时，保留键盘识别和手动校准。识别 0DB0:1901 / 1902 手柄键盘端点的方括号输出，并兼容 Insert（M1）和 Delete（M2）。这些键值取决于已设置的配置，不能当成每台机器的出厂值。
* 配置查询不产生按键事件。若 M 键被禁用、仅作为组合修饰键，或复制普通 XInput 按钮且没有独立信号，软件无法还原是哪一个物理键。日志里的“派发”表示已匹配规则并尝试发送，不代表游戏已接受输入。

## 其他图示与协议

下表的字节下标从 0 开始。Windows 为无报告编号的设备附加的首个 0 字节需先去掉。没有匹配到协议时优先使用手动校准，不尝试按 CPU、品牌或通用手柄的空闲位推断。

| 设备 | 本次识别依据与适用范围 |
| --- | --- |
| ROG Ally / Ally X | [InputPlumber](https://github.com/ShadowBlip/InputPlumber/blob/main/src/drivers/rog_ally/driver.rs) 使用左 F14、右 F15，[HHD](https://github.com/hhd-dev/hhd/blob/master/src/hhd/device/rog_ally/base.py) 也有左 F17、右 F18。仅匹配 0B05:1ABE / 1B4C 的键盘接口。0xA4 也见于切换模式，旧 A4/A5 信号仅保留显式校准。 |
| Legion Go / Go 2 | [设备编号](https://github.com/ShadowBlip/InputPlumber/blob/main/src/drivers/legion_go/mod.rs) 与 [状态报告](https://github.com/ShadowBlip/InputPlumber/blob/main/src/drivers/legion_go/hid_report.rs) 指定 60 字节，报告 04、命令 74。第 20 字节的 80、40、20、04 分别为 Y1、Y2、Y3、M3。 |
| Legion Go S | [独立 32 字节布局](https://github.com/ShadowBlip/InputPlumber/blob/main/src/drivers/legion_go_s/hid_report.rs)，1A86:E310 / E311 接口 06，第 3 字节的 01 与 02 对应左 Y1 和右 Y2。 |
| GPD | [Win 5](https://github.com/ShadowBlip/InputPlumber/blob/main/rootfs/usr/share/inputplumber/capability_maps/gpd_hid_type1.yaml) 的 2F24:0137、FF00 帧在第 9 / 10 字节分别报告 69 / 6A，松开归零。[部分旧机型](https://github.com/hhd-dev/hhd/blob/master/src/hhd/device/gpd/win/base.py) 可识别专用接口的 F14/F15、F20/F21。 |
| 一号本 | [OneX HID 帧](https://github.com/ShadowBlip/InputPlumber/blob/main/src/drivers/oxp_hid/hid_report.rs) 使用 1A86:FE00、64 字节 B2 报告，第 6 字节 22/23 表示按键，第 12 字节表示按下或松开。[APEX 左右相反](https://github.com/ShadowBlip/InputPlumber/blob/main/rootfs/usr/share/inputplumber/capability_maps/onexplayer_type8.yaml)。仅有串口输出的机型需通过原厂工具输出独立按键后校准。 |
| AYANEO | 依据 [AIR](https://github.com/ShadowBlip/InputPlumber/blob/main/rootfs/usr/share/inputplumber/capability_maps/ayaneo_type3.yaml)、[2 / 2S](https://github.com/ShadowBlip/InputPlumber/blob/main/rootfs/usr/share/inputplumber/capability_maps/ayaneo_type4.yaml)、[3](https://github.com/ShadowBlip/InputPlumber/blob/main/rootfs/usr/share/inputplumber/capability_maps/ayaneo_type7.yaml) 等配置识别 Ctrl+Win+F11/F10、Ctrl+Win+F15/F16 或 F21/F22。部分机型 LC/RC 位于顶部。键盘组合可能与外接键盘重合。 |
| PC 通用手柄 | 保留独立 HID 信号和键盘校准。没有将精英手柄拨片固定为通用 XInput 位。 |

## 验证

运行 `dotnet run --project tests/ClawButton.Tests -c Release`。测试包含构造的设备报告、异常回包、校准优先级和真实 GamepadService 事件顺序。Windows 设备枚举、厂商软件是否独占接口、固件配置及实际游戏中的效果仍需对应硬件验证。
