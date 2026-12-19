# NS2Pro 手柄 PC 连接器

用蓝牙把 **Switch 2 Pro** 或 **一对 Joy-Con 2** 连到 Windows。游戏里是一只手柄，回到主机时保留原配对。

**[下载安装包 · v1.2.0](https://github.com/ErenYaeger999/NS2ProCon/releases/download/v1.2.0/NS2Pro-1.2.0-win-x64-setup.exe)**　·　[便携版](https://github.com/ErenYaeger999/NS2ProCon/releases/download/v1.2.0/NS2Pro-1.2.0-win-x64-portable.zip)　·　[最新发布](https://github.com/ErenYaeger999/NS2ProCon/releases/latest)　·　[使用与排查](docs/usage.md)

支持 Windows 10 2004 及以上、Windows 11，需 x64 处理器和低功耗蓝牙（BLE）。安装包已带运行环境、Rust 核心和 Xbox 驱动，首次安装按默认选项继续即可。

## 连接手柄

打开蓝牙，在「连接指南」或「连接总览」选手柄，点击连接。无需在 Windows 中手动配对。

| 手柄 | 怎么进入连接模式 |
| --- | --- |
| **Switch 2 Pro** | 拔掉 USB 线，长按顶部充电口旁的 SYNC 小圆键，直到指示灯滚动 |
| **Joy-Con 2 · 左右合并** | 从主机取下两只手柄，分别长按内侧 SL 和 SR 之间的 SYNC，让两边同时滚灯 |

显示「已连接」后再启动游戏。**切回主机**时，先点「断开 PC 连接」，再按 HOME。

## 游戏输出怎么选？

- **Xbox 360（默认）** 适合大多数 PC 游戏，支持普通震动。想按 A 出 A，在「按键映射」选 Nintendo 布局。
- **Nintendo Switch 2 Pro（实验）** 保留原生键位。支持有线二代 Pro 的游戏可用六轴和 HD 震动。
- **PlayStation DualSense（实验）** 用于支持 PS 原生触觉或六轴的游戏。

断开手柄后，在「连接总览」点「选择游戏输出」。两个实验选项共用[可选组件](docs/enhancement-setup.md)。

**更新**　从 v1.2.0 起，启动时自动检查 GitHub 正式版。在「设置与诊断」点「更新并重启应用」即可原位升级。更早版本请先退出连接器，手动安装一次。

<p align="center">
  <img src="docs/images/overview.png" width="840" alt="连接总览，Switch 2 Pro 使用 Xbox 360 输出和 Nintendo 按键布局">
  <br><sub>连接总览 · 图中输入和性能数据为模拟值</sub>
</p>

[更新记录](CHANGELOG.md) · [Joy-Con 2](docs/usage.md#joy-con-2-左右合并) · [体感校准](docs/motion.md) · [震动兼容性](docs/haptics.md) · [开发与致谢](docs/development.md) · [MIT 许可](LICENSE) · [联系作者](mailto:945558278@qq.com)
