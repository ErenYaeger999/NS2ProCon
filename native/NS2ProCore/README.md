# NS2ProCore

Switch 2 Pro 与 Joy-Con 2 的共享 Rust 核心。只处理字节、配置和单调时间，不持有系统句柄，不读取设置，不执行蓝牙或驱动操作。每个手柄单独持有 Sequence 和 Tracker，断开或切换设备时重置。使用 Rust 1.82 或更新版本，无第三方 crate。

```shell
cargo test --locked --offline
cargo build --release --locked --offline
```

Rust 可直接调用各模块。其他语言通过 [C 头文件](include/ns2pro_core.h) 调用动态库，启动时先检查 ns2p_compatible()。ABI 改动须更新版本号并同步调用方。输入输出由调用方分配，调用返回后可立即释放。单个会话的状态由调用方串行访问。

| 模块 | 职责 |
| --- | --- |
| protocol | 广播识别、校准槽和响应校验、临时报告及体感指令 |
| input | 0x09 与 0x05/FD2、原始按键、摇杆、死区、电量、背键、两套布局 |
| joy | 左右合并、分侧电量和双马达震动 |
| stream / motion | 去重、断流恢复判定、六轴解码、静置校准和偏置扣除 |
| haptics | 双频、三段 HD 震动、测试波形及 BLE 编码 |
| pcm | DualSense 触觉的左右独立音高分析、瞬态检测和 5 毫秒分段 |
| output | Nintendo 与 DualSense 输入载荷，传输封装由宿主完成 |

## 接入约定

- 传入特征通知原文，首字节不含报告 ID。FD2 复用最近一次 Pro 供电状态，短包可含按键而没有有效六轴。先运行一次序号检查，再分发给按键和六轴。
- 布局 0 按字母，1 按位置。背键目标按 0 到 16 顺序为无、A、B、X、Y、L、R、ZL、ZR、+、−、LS、RS、上、下、左、右。保留原始输入供显示和录制。Nintendo 输出使用映射后的原生位序。
- 摇杆与六轴均为 Y 向上，角速度单位 °/s，加速度单位 g。计时器传原始单调时钟读数和每秒刻度，测试波形按 100 ns 计。震动幅度范围 0 到 1，频率字段是协议编码。
- Windows 通过 C ABI 加载 DLL。后续 Android 可用 NDK 和 JNI 接入，保留 Kotlin 的 GATT、Shizuku、uinput 和 DSU。Android 适配层需要转换摇杆 Y 轴方向，并按现有约定把左右扳机合入第 10、11 位。

协议测试使用 Windows 与 Android 已有样本。MIT 许可见 [LICENSE](LICENSE)。

Joy-Con 2 接入使用 ABI 2。每个组合单独持有 Set，双只模式从右侧接收六轴。传入原生报告 7 或 8，主侧切到 FD2 时传 5。每次转发前须收到两边 250 ms 内的有效输入。宿主用 ns2p_joy_ready 定时检查并在超时时回中，切换报告时用 ns2p_joy_reset 清除旧状态。

ABI 3 将旧的单帧 PCM 接口替换成 `ns2p_pcm_stream`。每条流使用独立、初始全零的 `ns2p_pcm_state`，出现跳号、断流或切换设备时清零。每次传入 32 对交错的 3 kHz 有符号 8 位左右触觉样本。实时模式按每 15 个采样点生成一个时隙，余数带入下一批。旧版 10 毫秒媒体通道设置 legacy=1，每次输出两个时隙。宿主按时隙数量调度，每个多段包只发送一次。
