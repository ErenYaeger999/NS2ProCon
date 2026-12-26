using NS2Pro.Core;
using System.Diagnostics;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Radios;
using Windows.Storage.Streams;

namespace NS2Pro.App.Services;

public sealed partial class ControllerService(AppSettings settings, EnhancementService enhancement,
    Func<ulong, BluetoothAddressType, CancellationToken, Task<BluetoothLEDevice?>>? openDevice = null,
    Func<bool>? screenshotEnabled = null, Action? screenshotRequested = null)
{
    public static readonly Guid InputUuid = new("7492866c-ec3e-4619-8258-32755ffcc0f8");
    private static readonly Guid JoyLeftUuid = new("cc1bbbb5-7354-4d32-a716-a81cb241a32a");
    private static readonly Guid JoyRightUuid = new("d5a9e01e-2ffc-4cca-b20c-8b67142bf442");
    private static readonly Guid JoyLeftRumble = new("289326cb-a471-485d-a8f4-240c14f18241");
    private static readonly Guid JoyRightRumble = new("fa19b0fb-cd1f-46a7-84a1-bbb09e00c149");
    private static readonly Guid ServiceUuid = new("ab7de9be-89fe-49ad-828f-118f09df7fd0");
    private static readonly Guid CommandUuid = new("649d4ac9-8eb7-4e6c-af44-1ea54fe5f005");
    private static readonly Guid ResponseUuid = new("c765a961-d9d8-4d36-a20a-5315b111836a");
    private CancellationTokenSource? cancellation;
    private Task? running;
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private volatile ConnectionInfo info = new(ConnectionPhase.Idle, "");
    private volatile ControllerInput? input;
    private volatile HapticSession? haptics;
    private volatile string hapticMessage = "连接手柄后可测试震动";
    private volatile bool systemSuspended;
    private GameOutputMode activeOutputMode;
    private readonly InputPerformance performance = new();
    private volatile MotionSession? motion;
    private volatile ControllerInputPump? inputPump;
    private volatile EnhancedAudioGuard? audioGuard;
    private volatile bool audioGuardUnavailable;
    private volatile InputStreamSession? inputSession;
    private volatile bool batteryIsSnapshot, batteryUnavailable;
    private Task previousGattWork = Task.CompletedTask;
    internal ControllerGrip Grip => settings.Grip;
    public bool BatteryIsSnapshot => batteryIsSnapshot;
    public (int? Left, int? Right) JoyBatteries => inputPump?.Batteries ?? default;
    public bool HasBatteryReading => !batteryUnavailable;
    public InputStreamSnapshot? InputStream => inputSession?.Snapshot;
    public ControllerInput? RecentPress => inputPump?.RecentPress;
    // Called on the input path. The returned action must only enqueue a request.
    private Action? GetScreenshotRequest() =>
        !systemSuspended && screenshotEnabled?.Invoke() == true ? screenshotRequested : null;

    internal RearButtonCapture? BeginRearButtonCapture()
    {
        var pump = inputPump;
        if (pump is null || systemSuspended || info.Phase != ConnectionPhase.Connected) return null;
        var capture = pump.BeginRearButtonCapture();
        if (pump == inputPump && !systemSuspended && info.Phase == ConnectionPhase.Connected) return capture;
        capture?.Dispose();
        return null;
    }
    internal MacroCapture? BeginMacroCapture()
    {
        var pump = inputPump;
        if (pump is null || systemSuspended || info.Phase != ConnectionPhase.Connected) return null;
        var capture = pump.BeginMacroCapture();
        if (pump == inputPump && !systemSuspended && info.Phase == ConnectionPhase.Connected) return capture;
        capture?.Dispose();
        return null;
    }
    public string? AudioWarning => audioGuardUnavailable ?
        "音频自动保持暂不可用，请在 Windows 声音设置确认扬声器和麦克风。" : audioGuard?.Warning;
    internal Func<Task<bool>>? GetAudioRefresh()
    {
        var guard = audioGuard;
        var session = inputSession;
        bool Available() => info.Phase == ConnectionPhase.Connected && !systemSuspended &&
            guard is { CanRefresh: true } && guard == audioGuard && session is { IsOpen: true } && session == inputSession;
        if (!Available()) return null;
        var token = session!.Token;
        // The confirmation dialog may outlive this particular physical connection.
        return () => Available() ? guard!.RefreshOutputAsync(token) : Task.FromResult(false);
    }
    public MotionStatus? Motion => motion?.Status;
    public bool CalibrateMotion()
    {
        var current = motion;
        if (systemSuspended || info.Phase != ConnectionPhase.Connected || current?.BeginCalibration() != true) return false;
        inputPump?.PauseForCalibration();
        return true;
    }
    public InputPerformanceSnapshot Performance => performance.Snapshot;
    public GameOutputMode ActiveOutputMode => activeOutputMode;
    internal ConnectionChecks? PreviewChecks { get; set; }
    internal ConnectionPresentation Presentation => new(info, settings.RequestedOutput, enhancement.Status, AudioWarning);
    public string OutputName => Presentation.Mode.Name();
    private long nativeHapticAt;
    public bool ReceivingNativeHaptics => Interlocked.Read(ref nativeHapticAt) is long at && at != 0 && Stopwatch.GetElapsedTime(at).TotalSeconds < 1;
    public ConnectionInfo Info => info;
    public ControllerInput? Input => input;
    public HapticStatus Haptics => haptics?.Status ?? new(false, settings.RumbleEnabled, false, false,
        info.HasLink ? hapticMessage : "连接手柄后可测试震动", 0, 0, 0, 0, 0, 0);
    public void ConfigureRumble() => haptics?.Configure(settings.RumbleEnabled, settings.RumbleStrength);
    public bool TestRumble(HapticTest pattern) => haptics?.BeginTest(pattern) == true;
    public void StopRumble() => haptics?.Stop();
    internal void ConfirmScreenshot() => haptics?.ConfirmScreenshot();
    public void SetSystemSuspended(bool value)
    {
        systemSuspended = value;
        if (value) {
            inputSession?.End("系统进入休眠", lost: true);
            if (info.HasLink) Publish(ConnectionPhase.WaitingForInput, "系统进入休眠；恢复后请重新长按 SYNC 连接。", info.Address, 0, info.Reports);
        }
        motion?.Clear("等待恢复后的新体感数据…");
        haptics?.SetInputAvailable(false);
        AppLog.Write("info", value ? "系统即将休眠，停止震动" : "系统已恢复，清除旧震动，等待新反馈");
    }
    public event Action<ConnectionInfo>? Changed;
    internal event Action<Exception>? AddressSaveFailed;
    private void ReportAddressSaveFailure(Exception error) => AddressSaveFailed?.Invoke(error);
    private readonly object statusGate = new();

    private void Publish(ConnectionPhase phase, string message, string? address = null, double hertz = 0, long reports = 0,
        ConnectionRemedy remedy = ConnectionRemedy.None)
    {
        ConnectionInfo next;
        lock (statusGate) {
            // A delayed radio callback must never undo a stop or a suspension.
            if (info.Phase == ConnectionPhase.Stopping && phase != ConnectionPhase.Idle) return;
            if (systemSuspended && phase == ConnectionPhase.Connected) return;
            next = new(phase, message, address, hertz, reports, remedy) {
                Output = phase switch {
                    ConnectionPhase.Preparing or ConnectionPhase.Idle or ConnectionPhase.Error => null,
                    ConnectionPhase.Stopping => info.Output,
                    _ => activeOutputMode
                }
            };
            info = next;
        }
        Changed?.Invoke(next);
    }

    public async Task StartAsync(bool replaceController = false)
    {
        if (AppSettings.IsPreview && PreviewChecks is null) { Publish(ConnectionPhase.Error, "当前是引导预览，不连接真实设备。正常启动应用即可连接。"); return; }
        await lifecycle.WaitAsync();
        try {
            if (running is { IsCompleted: false }) return;
            cancellation?.Dispose();
            cancellation = new();
            highRateInterrupted = false;
            activeOutputMode = settings.RequestedOutput;
            performance.Reset();
            Publish(ConnectionPhase.Preparing, "正在准备连接…");
            running = Task.Run(() => RunAsync(cancellation.Token, replaceController));
        } finally { lifecycle.Release(); }
    }

    internal async Task ClearErrorAsync(ConnectionInfo previous)
    {
        await lifecycle.WaitAsync();
        try {
            if (previous.Phase == ConnectionPhase.Error && ReferenceEquals(info, previous))
                Publish(ConnectionPhase.Idle, "");
        } finally { lifecycle.Release(); }
    }

    public async Task StopAsync()
    {
        await lifecycle.WaitAsync();
        try {
            bool hadLink = info.HasLink;
            if (running is { IsCompleted: false }) {
                Publish(ConnectionPhase.Stopping, "正在安全断开连接…", info.Address);
                cancellation!.Cancel();
                await running;
            }
            input = null; performance.Reset();
            Publish(ConnectionPhase.Idle, hadLink ? "PC 连接已断开。如需回到 NS2，请按 HOME。" : "已取消连接");
            AppLog.Write("info", "连接已停止，虚拟手柄已释放");
        } finally { lifecycle.Release(); }
    }

    public static async Task<string> CheckBluetoothAsync(bool enable = false, CancellationToken token = default)
    {
        var adapter = await NativeOperation.WaitAsync(BluetoothAdapter.GetDefaultAsync(), token, 10);
        if (adapter is null || !adapter.IsLowEnergySupported) throw new InvalidOperationException("电脑没有可用的蓝牙 LE 适配器");
        if (!adapter.IsCentralRoleSupported) throw new InvalidOperationException("此蓝牙适配器不支持 LE 中央角色，请更新蓝牙驱动或使用兼容的 USB 蓝牙适配器");
        var radio = await NativeOperation.WaitAsync(adapter.GetRadioAsync(), token, 10);
        if (radio is null) throw new InvalidOperationException("无法读取蓝牙状态，请在 Windows 设置中检查蓝牙适配器");
        if (radio.State != RadioState.On && enable) {
            if (await NativeOperation.WaitAsync(Radio.RequestAccessAsync(), token, 10) != RadioAccessStatus.Allowed ||
                await NativeOperation.WaitAsync(radio.SetStateAsync(RadioState.On), token, 10) != RadioAccessStatus.Allowed)
                throw new InvalidOperationException("请在 Windows 设置中开启蓝牙");
        }
        if (radio.State != RadioState.On) throw new InvalidOperationException("Windows 蓝牙已关闭");
        try {
            var identity = await NativeOperation.WaitAsync(Windows.Devices.Enumeration.DeviceInformation.CreateFromIdAsync(adapter.DeviceId), token, 3);
            return $"蓝牙 LE 已就绪 · {identity.Name}";
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) { AppLog.Write("warn", "蓝牙名称读取未完成，继续连接：" + error.Message); return "蓝牙 LE 已就绪"; }
    }

    private async Task RunAsync(CancellationToken token, bool replaceController)
    {
        try {
            Publish(ConnectionPhase.Preparing, "正在检查蓝牙与虚拟手柄…");
            var checks = AppSettings.IsPreview ? PreviewChecks! : new ConnectionChecks(
                async ct => {
                    var issue = SystemRequirements.GetIssue(Environment.OSVersion.Version, System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
                    if (issue is not null) throw new ConnectionFailure(issue, ConnectionRemedy.Diagnostics);
                    if (PrerequisiteService.Installing || enhancement.Status.Busy)
                        throw new ConnectionFailure("组件正在准备，请等待完成后连接。", ConnectionRemedy.None);
                    try { AppLog.Write("info", await CheckBluetoothAsync(token: ct)); }
                    catch (Exception error) when (!ct.IsCancellationRequested) { throw new ConnectionFailure(error.Message, ConnectionRemedy.Bluetooth); }
                },
                ct => enhancement.PrepareAsync(settings, token: ct),
                PrerequisiteService.CheckCommonDriverAsync);
            var grip = settings.Grip;
            var requested = settings.RequestedOutput;
            activeOutputMode = await checks.SelectAsync(requested, token);
            token.ThrowIfCancellationRequested();
            if (requested != activeOutputMode) AppLog.Write("warn", ConnectionPresentation.FallbackMessage);
            var search = new ControllerSearch(replaceController);
            while (!token.IsCancellationRequested) {
                while (systemSuspended) await Task.Delay(250, token);
                Publish(ConnectionPhase.Searching, grip != ControllerGrip.Pro ? grip.SyncInstructions() : search.Reconnecting ? "连接已断开，请长按顶部 SYNC 重新连接" : "长按手柄顶部 SYNC，直到指示灯循环闪烁");
                if (AppSettings.IsPreview) { await Task.Delay(Timeout.Infinite, token); return; }
                var found = await WaitForControllerAsync(token, search, grip, replaceController && !search.Reconnecting);
                if (systemSuspended) continue;
                var attempt = new ConnectionAttempt();
                try { search.EndAttempt(await ConnectAsync(found, attempt, token)); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) {
                    string message = attempt.Describe(error);
                    AppLog.Write("error", $"{message}\nHRESULT=0x{error.HResult:X8}\n{error}");
                    if (!token.IsCancellationRequested)
                        Publish(ConnectionPhase.Error, message, FormatAddress(found.Address), remedy: error is ConnectionFailure failure ?
                            failure.Remedy : ConnectionRemedy.None);
                    return; // Error is a stopped state: the retry button starts a fresh attempt.
                }
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) {
            AppLog.Write("error", error.ToString());
            if (!token.IsCancellationRequested)
                Publish(ConnectionPhase.Error, error.Message, remedy: error is ConnectionFailure failure ? failure.Remedy : ConnectionRemedy.Diagnostics);
        }
        finally { input = null; motion = null; inputPump = null; performance.Reset(); }
    }

    private sealed record DiscoveredController(ulong Address, BluetoothAddressType Type, short Rssi, long PreferenceRevision,
        ControllerGrip Grip, long SeenAt, DiscoveredController? Companion = null);
    private async Task<DiscoveredController> WaitForControllerAsync(CancellationToken token, ControllerSearch search, ControllerGrip grip, bool replace)
    {
        var ready = new TaskCompletionSource<DiscoveredController>(TaskCreationOptions.RunContinuationsAsynchronously);
        var preference = settings.GetAddressPreference();
        var targetAddress = grip == ControllerGrip.Pro ? search.BeginScan(preference) : "";
        var leftTarget = replace ? "" : settings.JoyLeftAddress;
        var rightTarget = replace ? "" : settings.JoyRightAddress;
        DiscoveredController? left = null, right = null;
        var scanGate = new object();
        using var searchHints = new CancellationTokenSource();
        async Task HintAsync() {
            try { await Task.Delay(TimeSpan.FromSeconds(25), searchHints.Token);
                if (ready.Task.IsCompleted || token.IsCancellationRequested) return;
                if (grip != ControllerGrip.Pro) {
                    Publish(ConnectionPhase.Searching, "请重新长按侧边 SYNC。要连接其他 Joy-Con 2，请点「更换手柄」。");
                    return;
                }
                Publish(ConnectionPhase.Searching, targetAddress.Length > 0 ?
                    "正在查找已记住的手柄。更换手柄请点击「更换手柄」，再长按新手柄 SYNC。" :
                    "仍在等待手柄。确认 USB 已拔掉，并长按充电口旁的 SYNC 小键。");
            } catch (OperationCanceledException) { }
        }
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Passive };
        watcher.Received += (_, args) => {
            // Windows emits an out-of-range sentinel containing stale advertisement data.
            if (!ConnectionAttempt.CanUseAdvertisement(args.BluetoothAddress, args.RawSignalStrengthInDBm, args.IsAnonymous)) return;
            foreach (var manufacturer in args.Advertisement.ManufacturerData) {
                if (manufacturer.CompanyId != ControllerProtocol.ManufacturerId) continue;
                var model = ControllerProtocol.DiscoveryModel(ReadBuffer(manufacturer.Data));
                if (!grip.Accepts(model)) continue;
                var expected = model switch {
                    ControllerModel.JoyLeft => leftTarget, ControllerModel.JoyRight => rightTarget, _ => targetAddress
                };
                var address = FormatAddress(args.BluetoothAddress);
                if (expected.Length > 0 && !address.Equals(expected, StringComparison.OrdinalIgnoreCase)) continue;
                var found = new DiscoveredController(args.BluetoothAddress, args.BluetoothAddressType,
                    args.RawSignalStrengthInDBm, preference.Revision, grip, Stopwatch.GetTimestamp());
                if (grip != ControllerGrip.JoyPair) { ready.TrySetResult(found); return; }
                lock (scanGate) {
                    if (ready.Task.IsCompleted || token.IsCancellationRequested || searchHints.IsCancellationRequested) return;
                    // Require recent overlapping discovery broadcasts, in either order.
                    bool Fresh(DiscoveredController? pad) => pad is not null && Stopwatch.GetElapsedTime(pad.SeenAt).TotalSeconds <= 8;
                    bool firstSide = !Fresh(left) && !Fresh(right);
                    if (model == ControllerModel.JoyLeft) left = found; else right = found;
                    if (Fresh(left) && Fresh(right) && left!.Address != right!.Address)
                        ready.TrySetResult(right with { Companion = left });
                    else if (firstSide)
                        Publish(ConnectionPhase.Searching, model == ControllerModel.JoyLeft ?
                            "已发现左手柄，请长按右手柄侧边 SYNC。" : "已发现右手柄，请长按左手柄侧边 SYNC。");
                }
            }
        };
        watcher.Stopped += (_, args) => {
            if (args.Error != BluetoothError.Success) ready.TrySetException(new InvalidOperationException($"蓝牙扫描已停止：{args.Error}"));
        };
        watcher.Start();
        var hint = HintAsync();
        try { return await ready.Task.WaitAsync(token); }
        finally { searchHints.Cancel(); watcher.Stop(); await hint; }
    }

    private async Task<InputStreamSnapshot> ConnectAsync(DiscoveredController found, ConnectionAttempt attempt, CancellationToken token)
    {
        ulong address = found.Address;
        string mac = FormatAddress(address);
        Publish(ConnectionPhase.Connecting, "正在建立临时蓝牙连接…", mac);
        hapticMessage = "正在连接震动通道…";
        AppLog.Write("info", $"发现 SYNC 广播，连接 {mac}；保留原有主机配对");
        void Stage(string name) { attempt.Stage = name; AppLog.Write("info", "连接阶段：" + name); }
        AppLog.Write("info", $"广播地址类型：{found.Type} · 信号 {found.Rssi} dBm");
        if (!previousGattWork.IsCompleted) {
            Stage("等待上次蓝牙请求结束");
            Publish(ConnectionPhase.Connecting, "正在等待 Windows 结束上次蓝牙请求，可取消连接…", mac);
            try { await StatefulOperationGate.WaitForSettlementAsync(previousGattWork, TimeSpan.FromSeconds(8), token); }
            catch (TimeoutException error) { throw new IOException("Windows 尚未结束上次蓝牙请求，请稍候再重试连接。", error); }
        }
        Stage("打开蓝牙设备");
        async Task<BluetoothLEDevice> OpenAsync(DiscoveredController pad)
        {
            using var opening = CancellationTokenSource.CreateLinkedTokenSource(token);
            opening.CancelAfter(TimeSpan.FromSeconds(15));
            return await (openDevice is not null ? openDevice(pad.Address, pad.Type, opening.Token) :
                NativeOperation.WaitAsync(pad.Type == BluetoothAddressType.Unspecified ? BluetoothLEDevice.FromBluetoothAddressAsync(pad.Address) :
                    BluetoothLEDevice.FromBluetoothAddressAsync(pad.Address, pad.Type), opening.Token, releaseLate: value => value?.Dispose()))
                ?? throw new InvalidOperationException("Windows 未能打开广播中的手柄。请重新长按 SYNC，并退出其他连接工具后重试。");
        }
        using var device = await OpenAsync(found);
        using var companion = found.Companion is null ? null : await OpenAsync(found.Companion);
        AppLog.Write("info", $"蓝牙设备访问：{device.DeviceAccessInformation.CurrentStatus} · 当前连接 {device.ConnectionStatus}");
        using var physical = new InputStreamSession(token);
        inputSession = physical;
        if (systemSuspended) { physical.End("系统进入休眠", lost: true); return physical.Snapshot; }
        var connection = new PhysicalConnection(this, settings, physical, device, attempt, mac, found.PreferenceRevision, found.Grip, companion);
        int sawConnected = device.ConnectionStatus == BluetoothConnectionStatus.Connected ? 1 : 0;
        void StatusChanged(BluetoothLEDevice sender, object args)
        {
            try {
                if (sender.ConnectionStatus == BluetoothConnectionStatus.Connected) Interlocked.Exchange(ref sawConnected, 1);
                else if (Volatile.Read(ref sawConnected) != 0 || physical.Snapshot.Reports > 0) {
                    if (physical.IsOpen) AppLog.Write("warn", $"蓝牙连接状态已断开 · 最后有效输入距今 {physical.Snapshot.LastInputAgeSeconds:F2} 秒");
                    physical.End("蓝牙连接已断开", lost: true);
                }
            } catch (Exception error) { physical.End("蓝牙会话已失效", lost: true, error: error); }
        }
        device.ConnectionStatusChanged += StatusChanged;
        try {
            if (companion is not null) companion.ConnectionStatusChanged += StatusChanged;
            await connection.RunAsync();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && (physical.TransportLost || physical.Failure is not null)) {
            if (physical.Failure is { } failure) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        } finally {
            physical.End("连接已结束");
            connectionPreference = null;
            previousGattWork = connection.WhenSettled;
            audioGuard = null; audioGuardUnavailable = false;
            try { device.ConnectionStatusChanged -= StatusChanged; } catch (Exception) { }
            if (companion is not null) try { companion.ConnectionStatusChanged -= StatusChanged; } catch (Exception) { }
        }
        return physical.Snapshot;
    }

    private static byte[] ReadBuffer(IBuffer buffer)
    {
        var bytes = new byte[buffer.Length];
        using var reader = DataReader.FromBuffer(buffer);
        reader.ReadBytes(bytes);
        return bytes;
    }
    public static string FormatAddress(ulong address) => string.Join(":", Enumerable.Range(0, 6).Reverse().Select(i => ((address >> (i * 8)) & 255).ToString("X2")));
}
