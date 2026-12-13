# v1.1.0 发布验证记录

2026-12-13 · Windows x64 · .NET SDK 10.0.402

## Nintendo Switch 2 Pro

在 Windows 上用蓝牙连接实体二代 Pro，通过 [VIIPER 与 USBIP](enhancement-setup.md) 输出一只有线二代 Pro。对比同一台电脑、同一连接下两版 FEFW Recomp 的日志。

| 版本 | 游戏识别结果 |
| --- | --- |
| 0.6.1 | 枚举到 `If_Hid 057e:2069`，`gamepad=0`，无法作为手柄使用 |
| 0.7.0-beta.1 | 同一设备变为 `gamepad=1`，识别为 Switch 手柄，启用加速度计、陀螺仪及 HD Rumble 2，进入中文游戏界面 |

游戏显示名称可能省略「2」。此处以设备 ID `057E:2069` 和游戏实际打开的接口为准。该移植版通过[编译时加入 libusb 支持](https://github.com/metrist38/fefw-recomp/pull/343)解决了识别问题。其他游戏仍需各自支持有线二代 Pro。

[协议回归](../tests/NS2Pro.Core.Tests/SwitchProChecks.cs)用 RenHDrum 0.6.0 生成的三段反馈检查蓝牙编码。满强度下保留左右各三个样本，另测单侧静音、独立样本数、强度缩放、限幅、停止与分包。游戏启用传感器和反馈通道后，具体场景里的体感精度和震动手感仍需实测。

## 构建和界面

- 核心检查覆盖三种输出、旧版偏好迁移、GL / GR、六轴、震动、驱动和连接失败恢复。另有 Python 离线协议和发布清单检查。
- [WinUI 测试](../tests/NS2Pro.UI.Tests/ConnectionChecks.cs)使用独立预览配置，检查 1200×870、850×650、600×650 三档窗口下的连接流程、焦点和布局。README 截图使用模拟数据。
- 正式包从已提交源码构建。发布目录检查包含版本号、源提交、依赖、许可证、驱动签名和逐文件 SHA-256。复现命令见[开发说明](development.md)。

应用与安装程序未做代码签名。本次未覆盖全新 Windows 10 / 11 的首次安装、所有蓝牙适配器及长时间游戏。
