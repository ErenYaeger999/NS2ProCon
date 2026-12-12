# NS2Pro手柄PC连接器

用蓝牙把 **Nintendo Switch 2 Pro 手柄** 连到 Windows，保留与 Switch 2 的配对。默认使用 Xbox 360（XInput）模式，支持游戏震动。

**[下载 Windows x64 正式版](https://github.com/ErenYaeger999/NS2ProCon/releases/latest)**　·　[历史版本](https://github.com/ErenYaeger999/NS2ProCon/releases)　·　[更新记录](CHANGELOG.md)

## 安装与连接

适用于 **Windows 10 2004（19041）及以上或 Windows 11**，需要 Intel / AMD x64 处理器和支持蓝牙 LE 中央角色的适配器。暂不支持 ARM64 和 32 位系统。

- **安装版（推荐）**　运行以 `-setup.exe` 结尾的安装包，已包含运行环境和 ViGEmBus 驱动。安装驱动需要管理员权限，若提示重启，请重启后再连接。
- **便携版**　完整解压以 `-portable.zip` 结尾的压缩包，运行 `NS2Pro.exe`。缺少驱动时按「连接指南」提示安装。

首次连接只需三步，无需在 Windows 蓝牙设置中手动配对。

1. 开启电脑蓝牙，拔掉手柄 USB 线。在「连接指南」点「开始连接」，或在「连接总览」点「连接手柄」。
2. **长按手柄顶部充电口旁的 SYNC 小圆键**，直到指示灯循环闪烁。
3. 显示「已连接」后，打开「手柄测试」检查按键和摇杆，或直接启动游戏。连接后指示灯持续闪烁是正常现象。

**切回 Switch 2** 时，先在应用中点「断开 PC 连接」，再按手柄上的 **HOME**。

<p align="center">
  <img src="docs/images/overview.png" width="900" alt="连接总览显示手柄按键、蓝牙回报率、本机转发耗时和电量">
  <br><sub>v1.0.0 连接总览 · 预览使用模拟数据</sub>
</p>

## 常用功能

| 想做什么 | 在哪里操作 |
| --- | --- |
| 查看手柄状态 | 「连接总览」显示电量、蓝牙回报率、当前输出和本机转发耗时 |
| 测试按键、摇杆和震动 | 「手柄测试」可查看按键高亮、摇杆轨迹和扳机状态，也能分别测试高低频震动 |
| 调整按键和摇杆死区 | 「按键映射」可选「按字母」（A → A）或「按位置」（A → B），死区范围为 0–30% |
| 调整震动强度、保持后台连接 | 「设置与诊断」可调节震动强度并开启后台运行。默认关闭窗口会断开连接，最小化可保持连接 |
| 换一只手柄 | 在「连接总览」点「更换手柄」，只让新手柄进入 SYNC 模式 |

HOME、截图和 C 键仅用于检测。暂不支持通过手柄耳机插孔播放声音。

## 背键与回报率

**GL / GR 背键映射**　两个背键默认未绑定。在「按键映射」中分别选择目标，或连接手柄后点「按键录入」。先松开所有按键，再单独按下并松开想绑定的键。录入时暂停游戏输入，按 Esc 可取消。

可选 ABXY、肩键、扳机、加减键、左右摇杆按下和十字键四个方向，共 16 个键。背键跟随 ABXY 布局，例如 GL 绑定 A 后，选择「按位置」会输出 B。设置保存在电脑上，所有游戏共用，不会改动主机配置。

**高回报率（实验）**　在支持的 Windows 11 上，断开手柄后，在「连接总览」的「按键布局」下方打开开关，再连接。程序会先测标准速度，再尝试 7.5 ms 的蓝牙连接间隔。几秒后可查看回报率和开关下方的结果。未提速或不稳定时自动回退。默认关闭，开启可能增加耗电、影响其他蓝牙设备。

## 可选原生触觉增强

日常游戏推荐「通用兼容」。需要六轴体感，或想体验游戏提供的 DualSense 原生触觉时，可试用增强模式。震感因游戏而异。

先断开 PC 连接，打开「连接总览 → 游戏模式」，选择「原生触觉增强（实验）」。按提示安装缺少的组件，再连接手柄。若增强检测失败且通用驱动可用，本次连接会自动使用 Xbox 输出。

- **体感瞄准**　进入「连接总览 → 体感测试与校准」，按提示将手柄静置约 2 秒，再到游戏或 Steam 中启用体感瞄准。六轴模式下，电量可能显示「上次读取」。
- **游戏可能显示 PS 按键图标**。可在游戏设置中查找 Xbox / ABXY 提示选项。部分游戏需要关闭该游戏的 Steam Input 才能使用原生触觉。
- **连接后电脑无声**　应用会尝试恢复原来的音箱或耳机。默认设备正确但仍无声时，在「连接总览」点「重新切换声音输出」。确认后，应用会短暂切到虚拟手柄，再切回当前音箱或耳机。如果只有游戏无声，可尝试重启游戏。

[增强组件安装与排查](docs/enhancement-setup.md) · [游戏震动与兼容性](docs/haptics.md) · [六轴体感](docs/motion.md)

## 更新与反馈

- **更新前**请先从托盘选择「断开并退出」，再运行新安装包或将便携版解压到原目录。个人设置和日志保存在 `%LOCALAPPDATA%\NS2Pro`，卸载会保留设置和共享驱动。
- **下载大小**见 [Release 附件](https://github.com/ErenYaeger999/NS2ProCon/releases/latest)。增强组件按需下载，完整下载约 35.5 MiB。应用目前未做代码签名。
- **连接失败**时，先用「连接指南」检查蓝牙和驱动。仍有问题可到「设置与诊断」导出诊断文件，通过左下角「联系与反馈」或 [945558278@qq.com](mailto:945558278@qq.com) 联系作者。

## 开发

<details>
<summary>构建、测试与打包</summary>

项目使用 C#、.NET 10 和 WinUI 3。按 [global.json](global.json) 安装 .NET SDK 10.0.402，在 Windows 上从仓库根目录运行 PowerShell。

```powershell
./scripts/build.ps1           # 运行核心检查并编译
./scripts/test-ui.ps1         # 在交互式桌面运行 WinUI 测试
./scripts/build-release.ps1 -OutputDirectory artifacts/release-new -SkipPackaging
```

最后一条命令在全新目录准备并检查发布文件，包含离线驱动和许可。正式生成安装包和 ZIP 前请先提交已审阅的源码，再运行 `./scripts/build-release.ps1`。

[开发工具](docs/pc-bridge.md) · [性能指标](docs/review-2026-10-18.md) · [蓝牙回报率调研](docs/ble-report-rate.md) · [v1.0.0 验证范围](docs/release-1.0.0.md)

</details>

## 许可证与致谢

本项目为独立工具，与任天堂、微软无隶属关系。原创代码采用 [MIT 许可证](LICENSE)。第三方组件、标志和素材的权利归各自权利人所有，随包许可见 `Licenses` 目录。

<details>
<summary>协议研究、开源项目与素材来源</summary>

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
| [hbashton / VIIPER](https://github.com/hbashton/VIIPER) | 按需下载、独立运行的触觉增强后端 |
| [vadimgrn / usbip-win2](https://github.com/vadimgrn/usbip-win2) | 增强模式使用的 USBIP 驱动 |

手柄示意图参考[任天堂官方正面图](https://www.nintendo.com/hk/hardware/switch2/accessories/assets/img/top/controller_switcher_img01.png)，Switch 2 标志参考 [Wikimedia 矢量资源](https://commons.wikimedia.org/wiki/File:Nintendo_Switch_2_logo_transparent_black.svg)。主题红色 `#E60012` 参考[任天堂官网样式](https://www.nintendo.com/jp/common/v3/css/shared.css)。应用图标为本项目原创，见 [App.svg](src/NS2Pro.App/Assets/App.svg)。

</details>
