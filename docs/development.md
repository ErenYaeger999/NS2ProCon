# 开发与致谢

## 构建与测试

桌面端使用 C#、.NET 10 和 WinUI 3。输入、按键映射、体感和震动由 [NS2ProCore](../native/NS2ProCore/README.md) 实现。开发机需要 [global.json](../global.json) 指定的 .NET SDK 10.0.402，以及带 Cargo 的稳定版 x64 Windows Rust 工具链。支持 MSVC 和 GNU。构建脚本优先使用仓库本地的 `.tools/rust/bin`，找不到时使用 PATH。构建 [Nintendo 体感后端](../third_party/viiper-ns2pro) 还需 Go 1.26.12 Windows x64（放在 `.tools/go/bin` 或 PATH）。构建脚本从固定 Git 提交导出源码、应用补丁、验证模块与程序 SHA-256。运行时保留发布目录中的 `ns2pro_core.dll` 和 `MotionBackend` 目录。

```powershell
./scripts/build.ps1           # 运行核心检查并编译
./scripts/test-ui.ps1 -SecondaryDisplay  # 在副屏运行 WinUI 测试，找不到副屏时退出
./scripts/test-installer.ps1  # 使用本地 Inno Setup 和隔离的测试 AppId
./scripts/build-release.ps1 -OutputDirectory artifacts/release-new -SkipPackaging
```

最后一条命令在全新目录准备并检查发布文件，包含离线驱动和许可。正式生成安装包和 ZIP 前请先提交已审阅的源码，再运行 `./scripts/build-release.ps1`。

应用和 WinUI 测试都采用 .NET 自包含发布，只裁剪声明支持裁剪的依赖。保留内置 COM 以支持音频设备、蓝牙参数和截图。新增 JSON 读写时，请为类型提供源生成上下文。更新 .NET 或 Windows SDK 后，用全新输出目录检查裁剪警告，尤其留意 WinRT 泛型和 COM 接口。

在蓝牙已开启的双屏机器上运行 `./scripts/test-ui.ps1 -SecondaryDisplay -VerifyAudio -VerifyBluetooth -VerifyScreenshot`，可检查音频端点、蓝牙适配器和实际截图。测试只读取音频与蓝牙状态。发布前还需用实物手柄回归连接、断开后的音频恢复、体感和震动。

安装版升级只在原安装目录中清理旧组件。瘦身移除的运行库按 v1.4.0 发布清单中的文件名和 SHA-256 核对，已修改的文件会保留。便携更新跳过清理，想回收旧文件占用的空间可将 ZIP 解压到新目录。

[开发工具](pc-bridge.md) · [性能指标](review-2026-10-18.md) · [蓝牙回报率调研](ble-report-rate.md) · [v1.2.0 验证范围](release-1.2.0.md)

## 发布与更新

发布脚本输出 `NS2Pro-X.Y.Z-win-x64-setup.exe`、`NS2Pro-X.Y.Z-win-x64-portable.zip` 和 `SHA256SUMS.txt`。先将三者传到同一份 `vX.Y.Z` 草稿，核对大小和摘要后再设为最新正式版。保持文件名和安装程序的 AppId 不变。

客户端匿名查询 [GitHub Releases](https://docs.github.com/en/rest/releases/releases#get-the-latest-release)。仅接受较新的正式版数字标签和本仓库对应的 x64 安装包。API 限流时回退到官方最新发布入口。下载使用固定版本路径，优先核对 GitHub 附件的 SHA-256，缺少摘要时使用同版本的校验文件。两者均依赖 GitHub 发布渠道，项目尚未签名。

发布前在 [CHANGELOG.md](../CHANGELOG.md) 顶部添加版本和日期，沿用 `## 1.4.0 — 2026-12-26` 格式。构建时将历史记录内嵌到应用。新版本优先展示发布说明的纯文本，缺少正文时按需读取对应标签的日志。日志内容不参与安装包选择或校验。

[安装器](../installer/NS2Pro.iss) 与 [客户端](../src/NS2Pro.App/Services/UpdateInstall.cs) 通过一次性事件确认启动，用进程句柄等待连接器退出。安装版按注册目录识别用户范围，便携版使用单独的更新路径。安装参数见 [Inno Setup 文档](https://jrsoftware.org/ishelp/topic_setupcmdline.htm)。运行隔离测试前，需要已解包的 Inno Setup 6.7.3 或通过 `-Compiler` 指定 ISCC.exe。

## 共享核心的维护

1. 共享源码在独立仓库 NS2ProCore 维护。Windows 固定 [源码快照](../native/NS2ProCore) 及 [提交和逐文件校验值](../native/NS2ProCore.lock.json)，单独克隆即可编译。Rust 自身无外部 crate 依赖，使用锁文件离线构建。
2. 在核心仓库修改代码，运行 `cargo fmt --check`、`cargo clippy --all-targets --locked -- -D warnings` 和 `cargo test --locked` 后提交。在 Windows 仓库运行 `./scripts/sync-rust-core.ps1 -Repository ../NS2ProCore -Revision <提交号>`，一起审查源码、锁文件和绑定变化。单独验证用 `./scripts/sync-rust-core.ps1 -Check`。回滚时指定之前通过验证的提交，并配套还原对应的 Windows 绑定。
3. MSBuild 生成并复制动态库。启动时通过 [RustCore.cs](../src/NS2Pro.Core/RustCore.cs) 校验 [C ABI](../native/NS2ProCore/include/ns2pro_core.h) 和结构大小。宿主管理单调时钟、线程、设备和设置，核心仅在同步调用期间借用内存。更改 ABI 时同时升级版本与绑定，并重跑构建、协议、断流和界面测试。
4. Windows 负责 WinRT BLE、音频保护、ViGEm 和 VIIPER。后续 Android 可在单独分支通过 NDK/JNI 加载同一核心，先对照按键位、摇杆 Y 轴、扳机与六轴样本，再接入现有 GATT、Shizuku、uinput 和 DSU。当前未改 Android 工程。

## Joy-Con 2 验证范围

左侧 0x07 和右侧 0x08 走独立蓝牙链路。输入与震动通道参考 [GATT 表](https://github.com/ndeadly/switch2_controller_research/blob/master/bluetooth_interface.md) 和 [报告格式](https://github.com/ndeadly/switch2_controller_research/blob/master/hid_reports.md)。两侧均从各自第一组摇杆校准槽读取，参照 [switch2-controllers 的校准实现](https://github.com/Nadeflore/switch2-controllers/blob/main/controller.py)。右侧可以切换到 0x05，左侧继续使用原通道。两边共用一个输出和取消信号。任意一路超过 250 ms 未更新，下一次看门狗检查会清空游戏输入。

离线检查覆盖首次输入、侧别、过期输入、切换通知、合并映射、左右震动包和断开清理。实机验收时需检查两种连接顺序、拔掉一侧时的回中和重连、左右单独震动、右手体感方向与静置校准、恢复原生报告，以及退出后回连主机。组合模式暂不请求实验高回报率。

## 许可证与致谢

本项目为独立工具，与任天堂、微软、索尼无隶属关系。连接器采用 [MIT 许可证](../LICENSE)。VIIPER 的修改和 Go 代码采用 [GPL-3.0-or-later](../third_party/viiper-ns2pro/LICENSE.txt)。第三方组件、标志和素材的权利归各自权利人所有，随包许可见 `Licenses` 目录。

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
