# 开发与致谢

## 构建与测试

项目使用 C#、.NET 10 和 WinUI 3。按 [global.json](../global.json) 安装 .NET SDK 10.0.402，在 Windows 上从仓库根目录运行 PowerShell。

```powershell
./scripts/build.ps1           # 运行核心检查并编译
./scripts/test-ui.ps1         # 在交互式桌面运行 WinUI 测试
./scripts/build-release.ps1 -OutputDirectory artifacts/release-new -SkipPackaging
```

最后一条命令在全新目录准备并检查发布文件，包含离线驱动和许可。正式生成安装包和 ZIP 前请先提交已审阅的源码，再运行 `./scripts/build-release.ps1`。

[开发工具](pc-bridge.md) · [性能指标](review-2026-10-18.md) · [蓝牙回报率调研](ble-report-rate.md) · [v1.1.0 验证范围](release-1.1.0.md)

## 许可证与致谢

本项目为独立工具，与任天堂、微软、索尼无隶属关系。原创代码采用 [MIT 许可证](../LICENSE)。第三方组件、标志和素材的权利归各自权利人所有，随包许可见 `Licenses` 目录。

| 作者 / 项目 | 本项目中的用途 |
| --- | --- |
| [任天堂 / GL 与 GR 按键设置](https://support.nintendo.com/jp/switch2/mastery/assingment/index.html) | 背键录入交互参考 |
| [ndeadly / switch2_controller_research](https://github.com/ndeadly/switch2_controller_research) | 广播、输入报告、校准读取及电源状态的协议资料 |
| [ZX8592 / Switch2ProWirelessViiper](https://github.com/ZX8592/Switch2ProWirelessViiper) | FD2 六轴通道与报告布局交叉核对 |
| [TommyWabg / Switch2Connect](https://github.com/TommyWabg/Switch2Connect) | 无线连接与 Xbox 桥接的实现参考 |
| [CareyScott / switch2controllerpc](https://github.com/CareyScott/switch2controllerpc) | 手柄连接与输入桥接的实现参考 |
| [Benjamin Höglinger-Stelzer / Nefarius：ViGEmBus](https://github.com/nefarius/ViGEmBus)、[ViGEmClient](https://github.com/nefarius/ViGEmClient) | 虚拟 Xbox 360 手柄驱动与客户端 |
| [Yann Bouteiller / vgamepad](https://github.com/yannbouteiller/vgamepad) | 随包的 ViGEmClient DLL 来自 vgamepad 0.1.0 |
| [Microsoft / Windows App SDK](https://github.com/microsoft/WindowsAppSDK)、[.NET](https://github.com/dotnet/runtime) | 原生界面、Windows 接口与运行环境 |
| [David Desmet / NaCl.Core](https://github.com/daviddesmet/NaCl.Core) | Windows 10 上的认证加密兼容实现 |
| [SDL](https://github.com/libsdl-org/SDL)、[Jacques Gagnon / BlueRetro](https://github.com/darthcloud/BlueRetro) | 震动协议、限幅策略与六轴坐标交叉核对 |
| [hbashton / VIIPER](https://github.com/hbashton/VIIPER) | 为 PlayStation 和 Nintendo 提供虚拟手柄的独立后端 |
| [vadimgrn / usbip-win2](https://github.com/vadimgrn/usbip-win2) | PlayStation 和 Nintendo 使用的 USBIP 驱动 |

手柄示意图参考[任天堂官方正面图](https://www.nintendo.com/hk/hardware/switch2/accessories/assets/img/top/controller_switcher_img01.png)，Switch 2 标志参考 [Wikimedia 矢量资源](https://commons.wikimedia.org/wiki/File:Nintendo_Switch_2_logo_transparent_black.svg)。主题红色 `#E60012` 参考[任天堂官网样式](https://www.nintendo.com/jp/common/v3/css/shared.css)。应用图标为本项目原创，见 [App.svg](../src/NS2Pro.App/Assets/App.svg)。
