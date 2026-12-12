# NS2 Pro 蓝牙回报率与实验模式

2026-12-12 · Windows 11 · v1.0.0

在支持的 Windows 11 上，断开手柄后打开「连接总览 → 高回报率（实验）」，再连接。开关默认关闭，目标间隔为 7.5 ms。实际结果以总览里的回报率和开关下的提示为准。已完成离线验证，尚未确认下列机器的真机提速效果。

## 如何判断是否提速

1. 主输入通道确定后，先测两秒标准模式。连接不稳定、读不到间隔或已经达到较高回报率时，保留现有连接。
2. 释放本次吞吐优先请求，申请 7.5 ms。收到系统确认后留一秒协商，再用完整的两秒窗口检查有效输入。慢速协商可多等一个窗口。通常约 5–8 秒能看到结果。
3. 只有读到更短且低于 15 ms 的间隔、有效输入至少 95 Hz、相对基线提升至少 20%，并通过间隔稳定性检查，才显示「高回报率已生效」。
4. 每两秒复查一次。两次连续未达标、系统拒绝或出现至少 500 ms 的输入中断时，退出本次尝试并恢复标准策略。若标准请求也不可用，交由系统管理。试验期间掉线后，自动重连会跳过提速，主动停止再连接可以重新尝试。

开关保存个人偏好。程序只对当前连接提出请求，退出后释放，不修改全局蓝牙配置。开启可能增加耗电、影响同时连接的其他设备。可在「设置与诊断」中查看带有「蓝牙参数请求」和「蓝牙回报率」的记录，区分系统是否接受、协商出的间隔和实收报告数。详见[连接策略](../src/NS2Pro.App/Services/ConnectionPreference.cs)与[测试](../tests/NS2Pro.Core.Tests/HighRateChecks.cs)。

## 本机实测

| 项目 | 结果 |
| --- | --- |
| 环境 | Windows 11 Build 22631，Intel 蓝牙 8087:0033，驱动 24.70.0.4 |
| 实际连接 | 对已连接的手柄只读查询 3 次，间隔均为 12 个单位，即 15 ms，允许跳过的连接事件数为 0 |
| 系统预设 | 吞吐优先 15 ms，均衡 30–60 ms，省电 90–180 ms |
| 此前一次完整会话 | 2,011 份有效报告，平均 65.9 Hz，最大间隔 33.2 ms，无断流恢复。其中原报告 56 份，FD2 公共报告 1,955 份 |

[连接代码](../src/NS2Pro.App/Services/ControllerService.BluetoothRate.cs)已在支持的系统上请求吞吐优先。按照[微软的间隔定义](https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothleconnectionparameters.connectioninterval?view=winrt-26100)，每单位为 1.25 ms。若每个连接事件收到一份新报告，15 ms 约为 66.7 Hz，7.5 ms 约为 133.3 Hz。真实回报率取决于手柄发送和主机收到的有效报告数量。

[输入处理](../src/NS2Pro.App/Services/ControllerInputPump.cs#L93)记录有效控制报告，[界面读数](../src/NS2Pro.Core/InputPerformance.cs)取最近两秒首末报告的平均间隔。加快界面刷新、重复写入虚拟手柄都不会增加无线输入样本。

## 7.5 ms 可行性

- 同款手柄的[第三方长测](https://github.com/LeonChrome/XinHeLianSheng-Pro2-Bridge/releases/tag/pro2-v1.3.22)记录了约 2 小时 10 分钟、FD2 平均 132.63 Hz，查询电量时出现过 30–38 ms 间隙。记录没有列出这次长测的完整软硬件组合。
- 该版本通过[自行构造参数对象](https://github.com/LeonChrome/XinHeLianSheng-Pro2-Bridge/blob/pro2-v1.3.22/source/final-three-in-one/windows/v60_viiper_app/Win11CustomConnectionParameters.cs#L7-L20)申请 7.5 ms。这种构造方式超出了[官方提供的预设](https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothlepreferredconnectionparameters?view=winrt-26100)。[自动启用条件](https://github.com/LeonChrome/XinHeLianSheng-Pro2-Bridge/blob/pro2-v1.3.22/source/final-three-in-one/windows/v60_viiper_app/Win11ValidatedConnectionProfile.cs#L13-L40)限定了系统蓝牙栈、Build 26200、Intel 8087:0026 和驱动 22.250.0.2，本机不匹配。
- 离线试验依据[微软接口定义](https://github.com/microsoft/windows-rs/blob/master/crates/libs/windows/src/Windows/Devices/Bluetooth/mod.rs#L2128-L2137)，用应用随附的 WinRT 运行库将两组自建对象转为偏好参数，再读回最小和最大间隔。12/12 和 6/6 均符合预期。试验未访问设备，操作系统是否接受以及实际协商值仍需真机验证。
- 若电脑蓝牙无法稳定提频，[其他项目的历史测试](https://github.com/duoduo-88/S2P-XInput-Lite/blob/18cfdad0d0dd374865b661e68f8167f88a1e36e0/README.md#L224-L235)还记录了 ESP32 桥接约 132 Hz、USB 有线约 250 Hz。两条路径都需要另行适配。

## 增强模式的本机转发

旧版 VIIPER 写入循环会在按键或扳机变化时立即唤醒。只有摇杆变化时，新值可能等到下一轮定时写入，代码中的 8 ms 等待可能受线程调度影响而延长。

用实际写入循环搭配内存流，每 15 ms 模拟一次纯摇杆输入。按 ABBA、BAAB 顺序各跑一组，每轮预热 20 帧，再送入 210 帧。统计从调用更新到新一帧完成内存写入的时间，重复写入仅计入总写入次数。

| 方案 | 独立转发的输入 / 注入量 | 中位耗时 | P95 | 窗口内总写入次数 |
| --- | ---: | ---: | ---: | ---: |
| A 原有逻辑 | 736 / 840 | 7.58 ms | 14.31 ms | 800 |
| B 每次更新都唤醒 | 815 / 840 | 0.12 ms | 2.21 ms | 1,180 |

较早的摇杆值可能被新值覆盖，耗时只统计实际转发的样本。立即唤醒能减少模拟等待，也增加了约 48% 的写入次数。

[增强模式写入循环](../src/NS2Pro.App/Services/ViiperGamepad.cs#L78)在摇杆或体感变化时唤醒，同一帧的按键、摇杆和六轴合并提交，保留短按队列、复位和定时刷新。用改后的真实写入逻辑分别注入 66.7 Hz 和 133.3 Hz 摇杆变化，两组均转发 420/420 帧，中位耗时分别为 0.070 ms 和 0.066 ms。以上内存流测试没有经过蓝牙、TCP、驱动或游戏。实际效果还需在游戏中复核。

## 建议的真机验证

1. 固定手柄、距离、输出模式和蓝牙环境，先关闭实验开关测基线，再开启并重新连接，最后关闭并重连作对照。
2. 分别记录[请求状态](https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothlepreferredconnectionparametersrequeststatus?view=winrt-26100)、[实际协商间隔](https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothledevice.getconnectionparameters?view=winrt-26100)和有效控制报告频率。用序号检查重复和丢帧，原报告和 FD2 分开统计，避免并行通道重复计数。
3. 每段稳定后至少测 60 秒，比较平均频率、报告间隔 P95、最大停顿和断流次数。只有真实输入稳定提速且长间隙未恶化才继续长测，覆盖摇杆、短按、震动、体感和电量查询。
4. 系统拒绝、没有实际提升或连接变差时，释放试验请求并恢复默认策略，重新读取间隔确认。避免全局修改系统蓝牙参数。
