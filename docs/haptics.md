# 游戏震动与兼容性

Xbox 360 使用 XInput 震动。Nintendo Switch 2 Pro 和 PlayStation DualSense 共用[可选输出组件](enhancement-setup.md)，各自接收对应手柄的反馈。

## Nintendo Switch 2 Pro（实验）

识别二代 Pro 的游戏或模拟器可以通过虚拟手柄发送 HD 震动。连接器读取 [VIIPER ns2pro 的左右震动块](https://github.com/hbashton/VIIPER/blob/v0.1.9-rc4.6.6/docs/devices/ns2pro.md)，每侧分别支持 1 至 3 个双频样本，保留包内顺序，逐个应用强度设置和振幅限制。例如 [RenHDrum 的 HD Rumble 2](https://ryuhdr.threedola.workers.dev/pro2-controller) 每 15 毫秒发一包，左右各含 3 个 5 毫秒样本。

多样本包只播放一次。Nintendo 模式按包的采样数安排下一次发送，写入耗时计入周期。队列最多保留 3 包，超过 35 毫秒的包会丢弃，防止游戏动作结束后仍在补震。收到停止指令就清空队列并优先归零。单样本反馈约 83 毫秒后超时，玩家灯更新不会延长震动。断开后，诊断日志分别统计写入、超限或过期、停止时取消的非静音包。

在「手柄测试 → 震动」中可以确认实体手柄是否能震动。游戏实际发送非零反馈时，界面会显示「正在接收 Nintendo HD 震动」。

## Xbox 360 游戏震动

默认使用 Xbox 360 / XInput 输出和现有 ViGEmBus，无需新增驱动、Python 或音频组件。到「设置与诊断 → 手柄震动」开启反馈并调整强度；到「手柄测试 → 震动」体验低频、高频、左右侧、轻点和短脉冲。每次测试自动结束，也可点「立即停止」。测试期间丢弃游戏震动，避免混入正在测试的效果；结束后等待游戏的新反馈。

游戏低／高频强度分别转换为两个 LRA 的低／高频分量，不能把 XInput 的两个电机直接理解为空间左右声道。内部帧保留独立左右频率与振幅，供测试及增强来源使用。强度默认 65%，BLE 振幅字段使用 500/1023 的软件上限；该上限不代表任天堂公布的连续工作安全额定值。频率参数为协议代码，尚未按实物测量标定为物理 Hz。

只有一个异步写入泵，最多一个在途写入；最短间隔 15 ms，慢适配器按实际写入耗时自然降低速率，状态更新合并而不积压。零反馈和断开有停止屏障。恒定效果定期刷新，不因游戏没有重复回调而过期。输入中断、系统休眠、断开与退出会清除效果；恢复后不会重放旧效果。写入错误会停用本次连接的震动并保留输入，诊断日志记录反馈次数、合并次数、写入次数和最长写入耗时。

连接仍使用 SYNC 临时 BLE 会话。新增写入仅用于瞬时震动，不发送主机配对、Flash 写入、固件或唤醒命令。回到 NS2 时，先断开 PC 连接，再按 HOME。

## PlayStation DualSense 触觉转 HD 震动（实验）

路径为：游戏原生 DualSense 触觉 → 虚拟 USB 音频端点 → 外部 VIIPER V5 → 本应用转换 → NS2 Pro BLE。它只消费后端专用的后置触觉采样，不录制系统、音乐、对白或前置扬声器声道。

要求：

- 手动模式需先运行提供 `dualsensecombinedaudioduplexv5` 和 VPCM V5 的 [hbashton/VIIPER](https://github.com/hbashton/VIIPER) 版本。普通旧版、仅 HID 的虚拟 DualSense 不满足触觉音频要求。自动管理模式由本应用检查和启动固定版本。
- 后端需要兼容的官方签名 [usbip-win2](https://github.com/vadimgrn/usbip-win2/releases) 驱动。自动管理在用户点击安装后才下载缺少的组件并调用官方安装器；检测、切换方式和修改端口都不触发安装，不修改测试签名或 Secure Boot 设置。
- 手动后端 API 默认端口 3242，可在「高级选项与组件来源」里修改；仅允许 IPv4 loopback，原软件需允许本机 API 连接，本应用不读取其密码。v0.8.5 为自动管理后端增加独立认证，见下方说明。

手动模式先启动后端，在「设置与诊断 → 游戏识别的手柄」选择 PlayStation DualSense，并在高级选项关闭「自动管理 VIIPER（推荐）」、设置端口并检测；自动管理无需另开后端。环境就绪后连接手柄，最后启动游戏。切换模式前先断开，同一会话只创建一种虚拟游戏设备。不要让其他手柄桥接软件同时接管实物手柄。保持系统主扬声器为原来的音箱／耳机；本应用不播放虚拟手柄扬声器、不提供麦克风。[六轴体感](motion.md) 需在游戏或 Steam 中启用。

原生触觉需要 PC 版本本身提供；部分游戏须关闭该游戏的 Steam Input 转换。单凭同名 NS2 版本支持 HD 震动，无法恢复 Steam 版本没有输出的效果。后端仍会转发普通 DualSense 双电机反馈作为同一模式内的回退；游戏不识别 DualSense 时，需退出游戏、改回 Xbox 模式并重新连接，不能根据暂时没震动自动换设备。

**先试手感**　在「连接总览 → 选择游戏输出」选 PlayStation DualSense，连接后打开「手柄测试 → 震动」，点「体验 PS 转 HD」。约 2 秒内，左侧先低频震动，右侧再高频震动，最后两侧一起从低频过渡到高频。演示由本机合成触觉数据，可随时停止，不计入游戏反馈。

**再确认游戏**　实际游戏触发原生触觉时，界面会显示「正在将 PS 原生触觉转为 HD 震动」。可回到「手柄测试 → 震动」核对本次连接的转换包数。只有普通震动指令时，连接器会保留普通反馈。转换无法复刻机械自适应扳机的阻力。

### 转换过程

- 校验 VPCM V5 帧，优先使用 [VIIPER 实时触觉通道 0x84](https://github.com/hbashton/VIIPER/blob/v0.1.9-rc4.6.6/device/dualsense/const.go#L98-L111)。同一批数据只处理一次。仅有 0x83 的旧后端按 10 毫秒媒体时钟兼容，可能受补零影响。普通震动只认 0x81 中当前有效的电机指令。
- Rust 分别分析左右 3 kHz 触觉信号，估计主频、双频强度和短促冲击。实时流每 15 个采样点形成一个 5 毫秒时隙，未满时隙的数据接入下一块。每侧每包两个或三个时隙。音高编码参考 [101Leafy 的实测](https://github.com/Frizti/Fritchii/pull/6) 与 [RenHDrum](https://ryuhdr.threedola.workers.dev/pro2-controller)，限制在现有协议码范围内，保留原强度设置和软件上限。实际触感受手柄和蓝牙适配器影响。
- 多段震动按序发送一次。队列最多 3 包，丢弃超过 35 毫秒的旧数据，避免卡顿后补震。手柄断连、停止或切换模式时清空。诊断日志分别记录实时及兼容采样数、忽略的媒体副本和写入、过期、取消的非静音包数。

### 许可与来源

连接器的震动转换使用 MIT 许可。协议布局参考 [Nintendo BLE 研究](https://github.com/ndeadly/switch2_controller_research/blob/master/bluetooth_interface.md)、[BlueRetro](https://github.com/darthcloud/BlueRetro/blob/master/main/bluetooth/hidp/sw2.h)、[SDL](https://github.com/libsdl-org/SDL/blob/main/src/joystick/hidapi/SDL_hidapi_switch2.c) 和 [VIIPER V5 文档](https://github.com/hbashton/VIIPER/blob/main/docs/devices/dualsense.md)。Nintendo 输出使用[独立的 GPL 体感后端](../third_party/viiper-ns2pro)，随应用附带对应源码。

DualSense 普通／改进型震动的启用标记及取消启用的停止方式另核对于 [SDL PS5 后端](https://github.com/libsdl-org/SDL/blob/main/src/joystick/hidapi/SDL_hidapi_ps5.c)；本应用只解析公开协议字段，没有移植上游实现。

## 验证

自动检查覆盖 BLE 编码、限幅、弱反馈、发送合并、停止、持续刷新、输入恢复、设置迁移、V5 CRC／序号／长度、立体频带转换，以及本机模拟服务器的输入与反馈生命周期。模拟服务器检查不等同于真实虚拟音频驱动或游戏通过。

可选的真实 ViGEm / XInput 回调检查（只驱动测试程序自己创建的虚拟设备，不连接实物手柄）：

```powershell
./.tools/dotnet/dotnet.exe run --project tests/NS2Pro.Core.Tests -c Release -r win-x64 -- --probe-feedback
```

### 本机实测 · 2026-10-17

- 160 项自动检查通过；实际 WinUI 窗口、五个页面和随包运行环境加载通过。
- ViGEm 原生集成检查收到 XInput 两路、微弱值和零反馈；通过输入签名识别测试程序自己创建的设备，避免向其他手柄发送震动。
- 用户确认测试页六种效果、左右区分、立即停止及震动同时操作按键／摇杆均正常；旁边 NS2 保持休眠。
- 独立 XInput 测试源向本应用的 Xbox 输出发送低频、高频、混合持续、微弱及三个短脉冲。用户确认持续段保持、脉冲和停止正常，并确认断开后 HOME 可直接回 NS2，无需重新配对。
- 本次会话日志记录 20 次游戏反馈、541 次震动写入，最慢写入 15.6 ms，输入平均 66.5 Hz。正常关闭测试版后完成最终停止、释放蓝牙与虚拟设备；XInput 枚举不再存在该设备。这些是当前链路的记录，不代表所有适配器的延迟上限。

0.8.0 另通过 224 项自动检查，以及本机真实 VIIPER 启动、虚拟 DualSense 和同设备容器音频端点验证。已验证外部后端不可用后切回自动管理，能直接复用已安装组件，不下载、不重装、不要求重启；停止后清除旧就绪状态。本机也有增强模式下实物 BLE 输入和震动会话记录。

0.8.2 增加回归检查，先复现了两处停止问题：蓝牙写入跨过原生采样有效期时漏发停止，以及取消 DualSense 震动启用后仍重复使用后端缓存值。修复后 227 项自动检查通过（带实际增强组件归档检查时为 230 项），覆盖真实 TCP 分段反馈、媒体快照不重播、普通／改进型启停、选择音频触觉及慢写入后的最终归零；通用恒定震动和最新状态合并检查继续通过。用户在《空之轨迹2》中复测，确认增强模式震动可以正常停止；此结论不代表已验证其原生触觉相较通用模式的提升。

本次游戏测试还发现增强连接后，Windows 的默认音频输入／输出可能切换到 DualSense。v0.8.3 及以前需要在系统声音设置中手动切回；v0.8.4 增加自动保持。原设备拔出或仍无声时可在系统声音设置中手动选择，必要时重进游戏；具体操作见 [使用与排查](usage.md#常见问题)。

### v0.8.4 · 2026-10-18

音频保护同时用于环境自检和实际增强连接。创建虚拟手柄前记录六种默认角色，以新增 DualSense HID 的设备容器识别关联音频端点，只恢复被该端点切走且原设备仍可用的默认值；非本次虚拟设备的变化会更新记忆值，避免恢复到用户已经不再使用的耳机。设备不明确或接口失败时退回手动处理，不修改音量、静音、驱动属性或每应用音频路由，也不禁用触觉音频端点。

本机真实虚拟设备测试人为触发了六种默认角色切换，均恢复原设备，移除后角色配置仍与初始一致；虚拟手柄反馈连接保持可用，输入、输出端点仍存在。单次观测恢复时间约 0.3–1.2 秒，不是跨设备延迟保证。用户安装候选包后确认增强连接时系统音频输入／输出、游戏声音和震动正常；更多音频适配器仍需验证。Windows 的默认设备切换接口 `IPolicyConfig` 属于未公开接口，失败时可在系统声音设置中手动选择设备；Core Audio 角色和端点接口核对 [Microsoft SDK](https://github.com/microsoft/win32metadata/blob/main/generation/WinSDK/RecompiledIdlHeaders/um/mmdeviceapi.h)，策略接口布局参考 [EarTrumpet](https://github.com/File-New-Project/EarTrumpet/blob/master/EarTrumpet/Interop/MMDeviceAPI/IPolicyConfig.cs)，本项目自行实现，不引入第三方音频库。

另修正蓝牙广告地址类型的传递，过滤 Windows `-127` 离开范围旧广播和无地址广播；设备访问由窗口线程发起，超时／取消后的迟到对象会释放。日志补充连接阶段、RSSI、GATT 状态及 HRESULT。网友仅反馈「发现广播后错误」，没有完整异常与环境信息，因此这些改进不构成该个案根因已确定或问题已解决的证明。

### 按键提示与增强兼容性 · 初步调研

PlayStation 模式创建的是 `dualsensecombinedaudioduplexv5`，游戏会看到 DualSense HID 和触觉音频端点；[VIIPER 的固定版本文档](https://github.com/hbashton/VIIPER/blob/v0.1.9-rc4.6.6/docs/devices/dualsense.md)与 [DS4Windows 的使用说明](https://github.com/hbashton/DS4Windows#keep-the-detail-lose-the-cable)均将原生游戏触觉建立在 DualSense 输出上。[Steamworks 文档](https://partner.steamgames.com/doc/features/steam_controller/steam_input_gamepad_emulation_bestpractices)说明按键图标由游戏依据输入来源或手柄类型选择。选择 DualSense 后，游戏可能显示 PS 按键图标。更改按键布局只会改变按键对应关系。

若游戏提供独立的提示样式设置，可尝试保持 DualSense 输出、只选 Xbox 图标；是否与触觉开关独立，须逐游戏验证。简单改成 Xbox 360 输出只能接收 [XInput 的低／高频双电机强度](https://learn.microsoft.com/en-us/windows/win32/api/xinput/ns-xinput-xinput_vibration)，不能保留这条 DualSense 原生触觉通道。VIIPER 虽提供音频 sidecar，但仅有音频端点不能保证游戏会为另一只 Xbox 设备生成 DualSense 专用触觉；同时呈现两种手柄还需解决游戏选择、反馈归属和重复输入问题。

初步调研未找到可直接接入、普遍保留原生触觉并强制 Xbox 图标的方案。后续可优先记录各游戏自带图标选项，再评估逐游戏适配；不把 Steam Input 转换或普通声音生成震动等同于保留原生触觉。本次仅记录限制与 TODO，程序行为未改动。

以上不能替代不同蓝牙适配器的兼容性测试。仍待验证：真实游戏原生触觉的提升、与 NS2 的震感对照、Windows 10 适配器及真实系统休眠恢复。环境通过和普通震动正常，不等于具体游戏的原生触觉效果已验证。

### v0.8.5 · 2026-10-18

频带分析继续保留左右独立能量，但不再把分析所得 Hz 直接写成任天堂协议控制码。改用 SDL 已有兼容路径的固定低／高载波码，避免没有标定依据的单位转换；这仍不代表完整恢复原生触觉，实物手感需另行比较。

自动管理后端新增 auth-v2 认证加密和端口进程归属检查；本机真实固定版后端已通过认证、虚拟 DualSense／音频端点自检，未认证 API 请求被拒绝。手动后端仍由原软件管理。专项调研、回报率和转发计时定义见[验证记录](review-2026-10-18.md)。

### 增强连接时的默认音频恢复 · 2026-12-12

本机日志记录了两次增强连接。每次在等待手柄时曾创建并移除一台临时 DualSense，正式连接后又出现第二轮默认输出恢复，时间晚于第一份输入报告。日志只能定位设备切换的时序，无法判断音箱何时实际出声。

常规预检现已取消临时设备。正式连接时，验证和转发共用同一台虚拟手柄。音频保护在添加设备后立即开始，按设备容器确认归属。若虚拟输入和输出已出现、播放先被切走，程序最多等 1.1 秒合并首次连续变更。写回后复查六个角色，要求播放选择连续稳定 1.25 秒。整个声音确认从设备加入起最多等待 5 秒，超时后提示并在后台继续检查。麦克风单独检查，缺少输入端点不会卡住手柄。

连接总览提供需要确认的「重新切换声音输出」。只有本次虚拟播放端点唯一、普通和多媒体默认播放设备一致时才尝试重切。它会短暂切到该虚拟输出，再切回用户当前选择。取消或异常也会尝试恢复，不操作麦克风或通信角色。自动保持不会主动把声音切到手柄。

回归检查使用模拟端点、回环后端和隔离的 WinUI 预览。实机复测时，先在原音箱上持续播放音乐，再反复连接和断开。检查等待 SYNC 时没有额外插拔、连接完成后音乐能继续播放、手动改到另一副耳机后不会被切回。默认设备回读成功仅能证明当前的设备选择。关于已打开的播放流如何迁移，见 [Microsoft 的音频流路由说明](https://learn.microsoft.com/en-us/windows/win32/coreaudio/stream-routing)。
