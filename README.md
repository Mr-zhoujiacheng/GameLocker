# Game Locker

> 专注于 Win 掌机 / 平板的快捷体验

Game Locker 是面向 Windows 掌机与平板的手柄 / 触控优先游戏启动器：把游戏与应用收进磁贴统一管理，从启动、编辑到设置全程不需要键鼠。

## 界面预览

<img src="docs/screenshots/home.png" width="860" alt="主页：磁贴、天气、壁纸与顶栏">

| 编辑磁贴 | 壁纸小组件 |
| :---: | :---: |
| <img src="docs/screenshots/edit-tile.png" width="430" alt="编辑磁贴"> | <img src="docs/screenshots/wallpaper-widget.png" width="430" alt="壁纸小组件"> |
| **设置** | **外观** |
| <img src="docs/screenshots/settings.png" width="430" alt="设置"> | <img src="docs/screenshots/appearance.png" width="430" alt="外观"> |

<img src="docs/screenshots/about.png" width="860" alt="关于">

## 特性

- **磁贴主页**：游戏与应用以磁贴展示，支持副页块切换（LT/RT）、拖拽换位与组合成组
- **手柄全流程操作**：启动、编辑、设置、呼出一只手柄搞定
- **触控 / 鼠标等价操作**：每项手柄操作都有对应的触控或鼠标操作
- **灵活添加**：按 X 添加，或直接把文件拖入窗口
- **侧边栏形态**：左停靠 / 右停靠 / 全屏三种布局，呼出与收起带滑动动画
- **全局呼出**：手柄组合键（按住 1 秒）或屏幕边缘向内滑动，任意应用前台时都能唤出
- **托盘常驻**：不占任务栏、不打断全屏游戏，点托盘图标即可呼出
- **个性化设置**：玻璃效果、背景颜色、窗口透明度；顶栏可显示时钟、电池、网络与手柄状态
- **系统顶栏（顶栏2）**：独立常驻桌面顶部，显示时间/日期、电量、网络、输入法与通知；可选 AppBar 占位、全屏自动隐藏、四档底盘材质
- **底栏（接管任务栏）**：停靠屏幕底部的应用栏，可彻底隐藏系统任务栏；显示位置支持主屏 / 鼠标所在屏 / 指定屏幕 / 所有屏幕，插拔显示器自动重建；触摸与手写笔走原生 HID 直读，点按、拖动、长按与鼠标一致
- **卡片分页编辑页**：项目编辑与组件设置改为卡片栈（基本 / 专属 / 高级 / 外观），LT/RT、左右滑动、点后卡或页脚键帽都能翻页，未保存改动有状态灯与离开守卫，触屏可直接拖入 exe / 文件夹

## 系统要求

| 项目 | 要求 |
| --- | --- |
| 系统 | Windows 10 10.0.19041 或更高 |
| 架构 | x64 |
| 运行时 | 无需额外安装（自包含，Windows App SDK 运行时已内嵌） |

## 快速开始

两种安装方式，任选其一：

**安装版（推荐）**

1. 到本仓库的 Releases 页面下载 `GameLocker-Setup-v*.exe`
2. 双击运行，按向导完成安装（无需管理员权限，装到当前用户目录）
3. 从开始菜单或桌面快捷方式启动 `Game Locker`

**免安装压缩包**

1. 到本仓库的 Releases 页面下载 `GameLocker-v*-win-x64.zip`
2. 解压到任意目录
3. 双击运行 `GameLocker.exe`

卸载：安装版走「设置 → 应用 → 已安装的应用 → Game Locker → 卸载」；压缩包直接删除目录即可。
两种方式共用 `%APPDATA%\GameLocker` 下的配置，卸载不会删除个人磁贴与设置。

首次启动后会生成一批随机尺寸的示例磁贴（每台机器都不一样），长按设置磁贴进入设置，
按需调整停靠位置、外观与呼出方式。

## 从源码构建

需要 .NET SDK 8；生成 PRI 资源索引还需要 Visual Studio 2022 Build Tools（`GameLocker.csproj` 中的 `AppxMSBuildToolsPath` 会自动指向它）。

```powershell
dotnet build GameLocker.csproj -c Release
```

产物位于 `bin\Release\net8.0-windows10.0.19041.0\win-x64\`。

## 操作说明

### 主页

| 手柄 | 触控 / 鼠标 |
| --- | --- |
| 方向键 | 点按磁贴选择 |
| A | 启动 · 展开组 · 切图 · 播放/暂停 |
| Y | 长按磁贴 = 关闭窗口 |
| R3 | 双击磁贴 = 编辑 |
| L3 | 长按设置磁贴 = 编辑模式 |
| X | 文件拖入窗口 = 添加 |
| LB / RB | 页内滚动 · 上一/下一曲 · 上一/下一张 |
| LT / RT | 切换副页块 |
| View | 点设置磁贴进入设置 |
| B | 隐藏托盘（向边缘滑 = 收起） |

### 编辑模式

| 手柄 | 触控 / 鼠标 |
| --- | --- |
| 按住拖动 | 拖到空位 / 磁贴 = 换位 |
| 轻点 | 标记磁贴（青色描边） |
| A / 标记 ≥ 2 | 轻点加号 = 组合成组 |
| Y | 拖到垃圾桶 = 删除 |
| B | 轻点设置磁贴 = 退出 |

### 设置

| 手柄 | 触控 / 鼠标 |
| --- | --- |
| 方向键 / A | 点分类进入 · 点开关调整 |
| B | 返回按钮 · 向边缘滑返回 |

### 全局呼出

| 手柄 | 触控 / 鼠标 |
| --- | --- |
| 组合键 | 按住 1 秒唤出窗口 |
| 全屏组合键 | 按住 1 秒切换全屏 |
| 托盘 / 边缘 | 点托盘图标 · 屏幕边缘内滑（反向滑 = 收起） |

### 小黄鸭：OptiScaler

在「编辑小黄鸭磁贴 → 插帧引擎 → OptiScaler」中，可设置帧生成、超分后端、宿主垂直同步、FPS 浮层、锐化覆盖、菜单缩放和游戏内菜单语言。设置在下次启动宿主时生效；新增画面选项默认沿用现有配置。

「检查更新」只查询 [OptiCaptureHost 的 GitHub 正式版本](https://github.com/tegraultra/OptiCaptureHost/releases/latest)。确认下载后，程序校验完整包，再启用新版本；旧运行目录保留。同版本的精简安装也可下载完整包补齐可选运行库。更新前请关闭插帧，下载过程中请留在编辑页。

由 GameLocker 启动宿主后，按 `Insert`（`Ins`）呼出 OptiScaler 菜单。简体中文菜单仅适用于带匹配汉化文件的运行时，当前目标是 `v2.10.80`；不兼容的上游版本继续使用原版菜单。需要英文时，在磁贴设置选回 `English（原版）` 后重启宿主。

## 目录结构

```
GameLocker/
├─ Assets/            图标等资源
├─ Controls/          自定义控件（提示条等）
├─ Models/            数据模型
├─ Services/          手柄、边缘手势、图标、设置等服务
├─ MainPage.xaml       主页磁贴
├─ AddItemPage.xaml    添加项目
├─ SettingsPage.xaml   设置入口
├─ GeneralPage.xaml    常规设置
├─ AppearancePage.xaml 外观设置
├─ TopbarPage.xaml     顶栏设置
├─ WidgetPage.xaml     小组件设置
├─ KeybindPage.xaml    控制设置
├─ AboutPage.xaml      关于
└─ ControlHelp.cs      操作对照表
```

## 反馈与支持

- 问题反馈：本仓库 Issues
- QQ 群：1109469118
- 打赏支持：[爱发电](https://afdian.com/a/MRZhou)

## 开源说明

本项目基于 [MIT License](LICENSE) 开源，永久免费，感谢支持 ：）！
