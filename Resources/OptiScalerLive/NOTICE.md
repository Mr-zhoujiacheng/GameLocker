# OptiScaler v0.9.5 for GameLocker

本目录的 OptiScaler.dll 由 GameLocker 在 2026-12-13 基于 [OptiScaler v0.9.5 源码](https://github.com/optiscaler/OptiScaler/tree/90d9568d576d93ebb2d6c1c207596d21e9900651) 修改构建，按随附的 GNU GPL v3 分发。保留上游版权和第三方许可。仅在游戏库 OPT 卡片选择正式版并匹配支持的原始文件时使用。游戏目录中的依赖库仍由原始软件包提供。

修改内容是为原有菜单渲染循环增加本地超分切换请求、结果反馈和实时状态读取。菜单关闭时也会同步引擎及 FSR4 档位。GameLocker 仓库的 `tools/OptiScalerLive/GameLockerUpscaler.h` 和 `tools/OptiScalerLive/Build.ps1` 包含全部修改和构建步骤。使用带 x64 C++ 工具和 Windows SDK 的 Visual Studio 2022，在独立的新目录中构建。

```powershell
git clone --depth 1 --branch v0.9.5 --recurse-submodules --shallow-submodules https://github.com/optiscaler/OptiScaler.git C:\opti-live-src
.\tools\OptiScalerLive\Build.ps1 -SourceDirectory C:\opti-live-src
```

构建脚本会修改该独立源码目录。输出为 `x64\Release\OptiScaler.dll`。资源包含编译时间，重新构建后应验证导出表，并将成品 SHA-256 更新到 `Services/OptiLiveUpscaler.cs`。原始文件校验值不能随构建变更。
