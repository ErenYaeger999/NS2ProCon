# NS2Pro 手柄 PC 连接器

用蓝牙把 **Switch 2 Pro** 或 **一对 Joy-Con 2** 连到 Windows。游戏里是一只手柄，回到主机时保留原配对。

**[下载安装包 · v1.5.0](https://github.com/ErenYaeger999/NS2ProCon/releases/download/v1.5.0/NS2Pro-1.5.0-win-x64-setup.exe)**　·　[便携版](https://github.com/ErenYaeger999/NS2ProCon/releases/download/v1.5.0/NS2Pro-1.5.0-win-x64-portable.zip)　·　[最新发布](https://github.com/ErenYaeger999/NS2ProCon/releases/latest)　·　[使用与排查](docs/usage.md)　·　[安卓版](#安卓版)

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
- **PlayStation DualSense（实验）** 可将支持 DualSense 的游戏发来的原生触觉转为 HD 震动。连接后在「手柄测试 → 震动」点「体验 PS 转 HD」即可试手感。支持六轴，默认按 C 键点击触摸板，在「按键映射」可改为滑动。

断开手柄后，在「连接总览」点「选择游戏输出」。两个实验选项共用[可选组件](docs/enhancement-setup.md)。

**[背键宏](docs/usage.md#pro-手柄的背键与高回报率)**　可为 Pro 的 GL、GR 分别录制组合键和连招，选择执行一次或按住循环。

**[手柄截图](docs/usage.md#手柄截图)**　按一下 Pro 或左 Joy-Con 2 的截图键，保存当前窗口并轻震提示。在「设置与诊断 → 手柄截图」可更换保存目录、改截整屏或试截一张。

**更新**　从 v1.2.0 起，启动时自动检查 GitHub 正式版。在「设置与诊断」点「更新并重启应用」即可原位升级。v1.4.0 起可先查看更新内容和历史日志。更早版本请先退出连接器，手动安装一次。

<p align="center">
  <img src="docs/images/overview.png" width="840" alt="连接总览，Switch 2 Pro 使用 Xbox 360 输出和 Nintendo 按键布局">
  <br><sub>连接总览 · 图中输入和性能数据为模拟值</sub>
</p>

## 安卓版

[NS2ProCon Android](https://github.com/ErenYaeger999/NS2ProCon-Android) 支持 Android 11 及以上的手机和平板。可用蓝牙连接 **Switch 2 Pro**，也能把 **左右两只 Joy-Con 2** 合成一只手柄。

- **玩安卓游戏**　连接器已内置 Shizuku 安装包。跟随首页提示安装、启动和授权，看到「游戏手柄就绪」后进入支持外接手柄的游戏。
- **测手柄或玩模拟器**　可直接测试按键和摇杆，或用 DSU 转发按键与体感，无需 Shizuku。

**[下载安卓 APK · v0.4.0](https://github.com/ErenYaeger999/NS2ProCon-Android/releases/download/v0.4.0/NS2ProCon-Android-v0.4.0.apk)**　·　[安卓使用说明](https://github.com/ErenYaeger999/NS2ProCon-Android#安装与连接)　·　[安卓最新发布](https://github.com/ErenYaeger999/NS2ProCon-Android/releases/latest)

---

[更新记录](CHANGELOG.md) · [Joy-Con 2](docs/usage.md#joy-con-2-左右合并) · [体感校准](docs/motion.md) · [震动兼容性](docs/haptics.md) · [开发与致谢](docs/development.md) · [MIT 许可](LICENSE) · [联系作者](mailto:945558278@qq.com)
