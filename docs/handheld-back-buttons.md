# 掌机背键排查与协议依据

## 微星 Claw 8 AI+ A2VM（Core Ultra 7 258V）

面向屏幕握持时，左手是 **M2**，右手是 **M1**。旧版按物理位置保存 BackLeft / BackRight，本次保留存档中的左右位置并纠正名称。如果曾按旧标签反向校准，请先清除这两个校准。

1. 在游戏映射卡片的编辑页或手柄映射组件里点图上的 M2 或 M1，选择“检测微星背键”。若已识别两个独立键，先用“按手柄选键”分别测试两侧，无需改写。录入时会临时开启背键监听，不要求已有映射。
2. 若当前是组合模式、禁用或没有独立输出，Claw 8 AI+ A2VM 的 XInput 固件 0217 / 0219 可选择“确认写入独立背键”。这会备份并改写手柄两个槽和 M 键模式，切为宏模式，分别输出左方括号 `[` 和右方括号 `]`。原键在所有应用中生效。请关闭其他手柄配置工具，操作时不要断开手柄。再次检测后可选择“确认恢复原背键设置”。备份保存在本机的 `%LOCALAPPDATA%\GameLocker\Claw-*.bak`，恢复前请保留。若固件未核实或没有此选项，退出 GameLocker，打开 MSI Center M，在手柄模式中手动设置这两个单键。其他独立键可用“校准物理背键”。
3. 在组件里为左右背键选择不同输出，保存后点按主页组件开启，收起启动器和卡包，再用记事本测试。游戏卡片的映射要在目标游戏前台测试。手柄目标只在启动器内生效。
4. 打开“记录运行日志”后重新检测并启用映射，按左右背键各两次，并测试一次长按松开。导出日志查找 `[背键]`。如果只有正面 `[Claw 键]` 事件，请先检查当前手柄模式和 M 键配置。若应用阻止 MSI Center M 打开，请完全退出 GameLocker 再调原厂设置。

自动识别按原始键盘设备路径区分 Claw 与外接键盘。Raw Input 仅观察输入，固件产生的原始键仍可能传给游戏，请避免游戏里已占用的键。手动键盘校准按键值和修饰键全局匹配，同名外接键也可能触发，请选不常用的键。不要把两个背键配置为同一输出。手柄映射组件的手柄目标仅供启动器内部使用，发给游戏请选键盘或鼠标。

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
