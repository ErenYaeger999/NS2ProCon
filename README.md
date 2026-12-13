# NS2Pro手柄PC连接器

用蓝牙把 **Nintendo Switch 2 Pro 手柄** 连到 Windows，保留与主机的配对。支持游戏震动、GL / GR 背键映射和摇杆死区调整。

**[下载 Windows x64 正式版](https://github.com/ErenYaeger999/NS2ProCon/releases/latest)**　·　[更新记录](CHANGELOG.md)　·　[使用与排查](docs/usage.md)

## 第一次连接

需要 Windows 10 2004 或更高版本、x64 处理器和低功耗蓝牙（BLE）。推荐安装 `-setup.exe`。使用便携版请完整解压，再运行 `NS2Pro.exe`。

1. 打开电脑蓝牙，拔掉手柄 USB 线。在「连接指南」按提示检查环境，点「开始连接」。
2. **长按充电口旁的 SYNC 小圆键**，直到指示灯循环闪烁。无需在 Windows 中手动配对。
3. 显示「已连接」后启动游戏。**切回 Switch 2** 时，先点「断开 PC 连接」，再按 **HOME**。

## 游戏该选哪种手柄？

| 使用场景 | 游戏识别的手柄 |
| --- | --- |
| 大多数 PC 游戏，使用 XInput 和普通震动 | **Xbox 360**（默认） |
| 游戏支持 PS 原生触觉或六轴体感 | **PlayStation DualSense**（实验） |
| 游戏或模拟器支持有线二代 Pro，想用原生键位、六轴或 HD 震动 | **Nintendo Switch 2 Pro**（实验） |

**只想按 A 出 A？** 保持 Xbox 360，在「按键映射」选 Nintendo 布局。

切换前先断开手柄，在「连接总览」点「选择手柄类型」。Nintendo 和 PlayStation 共用[可选组件](docs/enhancement-setup.md)，按提示安装即可。

<p align="center">
  <img src="docs/images/overview.png" width="840" alt="连接总览，Xbox 360 输出搭配 Nintendo 按键布局，预览使用模拟数据">
  <br><sub>连接总览 · 图中输入和性能数据为模拟值</sub>
</p>

[组件安装](docs/enhancement-setup.md) · [体感校准](docs/motion.md) · [震动兼容性](docs/haptics.md) · [开发与致谢](docs/development.md) · [MIT 许可](LICENSE) · [联系作者](mailto:945558278@qq.com)
