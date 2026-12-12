# Python 诊断后备工具

Windows x64 上的开发工具，用于验证蓝牙输入和 Xbox 360 输出。日常使用 WinUI 应用无需安装这些依赖。以下命令在仓库根目录、Python 3.12 x64 虚拟环境中运行。

## 无设备检查

~~~powershell
py -3.12 -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.lock.txt
.\.venv\Scripts\python.exe tools\test_protocol.py
.\.venv\Scripts\python.exe tools\pc_bridge.py --check
~~~

协议测试只需要基础依赖。预检会核对基础依赖和可选的 vgamepad 版本。尚未安装时会列出缺项，并以非零状态退出。预检不会扫描蓝牙、导入 vgamepad 或打开 ViGEmBus，也不验证驱动是否可用。请直接运行上述 Python 命令，已有的 **Start-PC.cmd** 会先尝试开启蓝牙。

## 需要实际桥接时

**安装 vgamepad 0.1.0 可能启动驱动安装器。** 上游 Windows 构建脚本在未检测到 ViGEmBus 时会调用随附的 1.17.333.0 MSI。驱动作用于整个系统，虚拟环境无法隔离它。建议先通过应用安装包准备 ViGEmBus 1.22.0。若已安装新版本而仍提示安装旧版，请取消 MSI，避免改动共享驱动。

确认接受上述安装行为后再安装可选依赖。

~~~powershell
.\.venv\Scripts\python.exe -m pip install -r requirements-bridge.txt
.\.venv\Scripts\python.exe tools\pc_bridge.py --check
~~~

退出 WinUI 应用和其他桥接工具，开启蓝牙，拔掉手柄 USB 线，然后执行下面的命令并长按 SYNC。按 Ctrl+C 断开。

~~~powershell
.\.venv\Scripts\python.exe tools\pc_bridge.py
~~~

桥接会在 **artifacts/bridge-last-session.json** 写入本次统计，包括设备地址和输入状态。分享前请删去个人设备信息。
