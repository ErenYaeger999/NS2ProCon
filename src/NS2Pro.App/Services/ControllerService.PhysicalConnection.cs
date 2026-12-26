using NS2Pro.Core;
using System.Diagnostics;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace NS2Pro.App.Services;

public sealed partial class ControllerService
{
    private Task<GameOutputSession> OpenEnhancedOutputAsync(CancellationToken token) =>
        enhancement.OpenForConnectionAsync(EnhancementService.Port(settings), token, activeOutputMode);

    /// <summary>All state and resource lifetimes below belong to a single physical connection.</summary>
    private sealed class PhysicalConnection(ControllerService owner, AppSettings settings, InputStreamSession physical,
        BluetoothLEDevice device, ConnectionAttempt attempt, string mac, long preferenceRevision,
        ControllerGrip grip, BluetoothLEDevice? companion)
    {
        private readonly GattOperationLane lane = new(physical);
        private Task hapticWork = Task.CompletedTask;
        private MotionSession? motion;
        private readonly Stopwatch clock = new();
        private CancellationToken Token => physical.Token;
        public Task WhenSettled => Task.WhenAll(lane.WhenSettled, hapticWork);

        private void Stage(string name)
        {
            attempt.Stage = name;
            AppLog.Write("info", "连接阶段：" + name);
        }

        public Task RunAsync() => WithLinkAsync(device, async primary => {
            using var preference = owner.OpenPreference(device, Token, grip);
            owner.connectionPreference = preference;
            try {
                if (companion is null) await StartOutputAsync(primary, null, preference);
                else await WithLinkAsync(companion, left => StartOutputAsync(primary, left, preference));
            } finally {
                if (physical.TransportLost && preference.SkipHighRateOnReconnect) owner.highRateInterrupted = true;
            }
        });

        // Nest the left link inside the primary link. Both share cancellation and a
        // single game output. Services stay alive until callbacks and writes finish.
        private async Task WithLinkAsync(BluetoothLEDevice link, Func<IReadOnlyList<GattCharacteristic>, Task> use)
        {
            var token = physical.Token;
            Stage("建立蓝牙会话");
            using var session = await lane.RunAsync("建立 GATT 会话", () => GattSession.FromDeviceIdAsync(link.BluetoothDeviceId), token, 15,
                releaseLate: value => value?.Dispose());
            int sawActiveSession = session?.SessionStatus == GattSessionStatus.Active ? 1 : 0;
            void SessionChanged(GattSession sender, GattSessionStatusChangedEventArgs args) {
                if (args.Status == GattSessionStatus.Active) Interlocked.Exchange(ref sawActiveSession, 1);
                else if (args.Error != BluetoothError.Success || Volatile.Read(ref sawActiveSession) != 0 || physical.Snapshot.Reports > 0) {
                    if (physical.IsOpen) AppLog.Write("warn", $"GATT 会话已结束 · {args.Status} · {args.Error}");
                    physical.End("GATT 会话已结束", lost: true);
                }
            }
            if (session is not null) session.SessionStatusChanged += SessionChanged;
            try {
                if (session is not null) session.MaintainConnection = true;
                Stage("读取手柄服务");
                var discovery = await lane.RunAsync("读取手柄服务", () => link.GetGattServicesForUuidAsync(ServiceUuid, BluetoothCacheMode.Uncached), token, 20,
                    value => { foreach (var item in value.Services) item.Dispose(); });
                using var discoveredServices = new ServiceCollection(discovery.Services);
                AppLog.Write("info", $"服务读取：{discovery.Status} · 协议错误 {discovery.ProtocolError?.ToString("X2") ?? "无"} · 数量 {discovery.Services.Count}");
                if (discovery.Status != GattCommunicationStatus.Success || discovery.Services.Count == 0)
                    throw new InvalidOperationException($"未能读取手柄服务（{discovery.Status}），请重新长按 SYNC，并检查是否有其他连接工具占用。");
                var service = discovery.Services[0];
                Stage("读取输入通道");
                var characteristics = await lane.RunAsync("读取输入通道", () => service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached), token, 15);
                AppLog.Write("info", $"通道读取：{characteristics.Status} · 协议错误 {characteristics.ProtocolError?.ToString("X2") ?? "无"} · 数量 {characteristics.Characteristics.Count}");
                if (characteristics.Status != GattCommunicationStatus.Success) throw new InvalidOperationException($"无法读取手柄输入通道（{characteristics.Status}）");
                await use(characteristics.Characteristics);
            } finally {
                if (session is not null) {
                    try { session.SessionStatusChanged -= SessionChanged; } catch (Exception) { }
                    try { session.MaintainConnection = false; } catch (Exception) { }
                }
            }
        }

        private async Task StartOutputAsync(IReadOnlyList<GattCharacteristic> characteristics,
            IReadOnlyList<GattCharacteristic>? left, ConnectionPreference preference)
        {
            var token = Token;
            GattCharacteristic Find(Guid id) => characteristics.FirstOrDefault(x => x.Uuid == id)
                ?? throw new InvalidOperationException($"手柄缺少所需蓝牙通道 {id}");
            var command = Find(CommandUuid);
            var response = Find(ResponseUuid);
            var reportCharacteristic = Find(grip == ControllerGrip.JoyPair ? JoyRightUuid : InputUuid);
            GattCharacteristic? companionReport = null;
            Stage("读取摇杆校准");
            var calibration = await ReadCalibrationsAsync(command, response, physical, lane, token, grip != ControllerGrip.Pro);
            if (left is not null) {
                GattCharacteristic Left(Guid id) => left.FirstOrDefault(c => c.Uuid == id)
                    ?? throw new InvalidOperationException($"左手柄缺少蓝牙通道 {id}");
                companionReport = Left(JoyLeftUuid);
                var other = await ReadCalibrationsAsync(Left(CommandUuid), Left(ResponseUuid), physical, lane, token, true);
                calibration = [other[0], calibration[0]];
            }
            Stage("创建游戏输出");
            var factory = new GameOutputFactory(() => new VirtualGamepad(), owner.OpenEnhancedOutputAsync);
            if (owner.activeOutputMode == GameOutputMode.DualSenseExperimental)
                owner.Publish(ConnectionPhase.Connecting, "正在验证虚拟手柄与触觉音频…", mac);
            else if (owner.activeOutputMode == GameOutputMode.Switch2Pro)
                owner.Publish(ConnectionPhase.Connecting, "正在验证虚拟 Switch 2 Pro…", mac);
            await using var session = await factory.OpenAsync(owner.activeOutputMode, PrerequisiteService.CheckCommonDriverAsync, token);
            token.ThrowIfCancellationRequested();
            if (owner.activeOutputMode != session.Mode) {
                owner.activeOutputMode = session.Mode;
                AppLog.Write("warn", ConnectionPresentation.FallbackMessage);
                owner.Publish(ConnectionPhase.Connecting, ConnectionPresentation.FallbackMessage, mac);
            }
            bool enhanced = session.Mode == GameOutputMode.DualSenseExperimental;
            owner.audioGuard = session.Audio;
            owner.audioGuardUnavailable = enhanced && session.Audio is null;
            var output = session.Output;
            owner.performance.Reset();
            output.InputForwarded += owner.performance.RecordForward;
            if (settings.MotionEnabled(session.Mode)) {
                var saved = settings.CalibrationFor(grip);
                owner.motion = motion = new(saved?.Address == mac ? saved.Bias : null, grip: grip);
            }
            var vibrationUuid = grip == ControllerGrip.JoyPair ? JoyRightRumble : HapticProtocol.BluetoothUuid;
            var vibration = characteristics.FirstOrDefault(x => x.Uuid == vibrationUuid);
            var leftVibration = left?.FirstOrDefault(x => x.Uuid == JoyLeftRumble);
            var motionInput = characteristics.FirstOrDefault(x => x.Uuid == MotionProtocol.InputUuid);
            var rumble = OpenFeedback(output, vibration, leftVibration, session.Mode);
            void NativeFeedback(HapticFrame frame) {
                if (!physical.IsOpen) return;
                if (!frame.IsSilent) Interlocked.Exchange(ref owner.nativeHapticAt, Stopwatch.GetTimestamp());
                rumble?.SubmitRich(frame);
            }
            void XboxFeedback(byte low, byte high) { if (physical.IsOpen) rumble?.SubmitXbox(low, high); }

            try {
                owner.haptics = rumble;
                if (rumble is not null) {
                    output.RumbleChanged += XboxFeedback;
                    if (output is ViiperGamepad native) native.NativeHaptics += NativeFeedback;
                }
                clock.Start();
                owner.batteryIsSnapshot = false;
                owner.batteryUnavailable = true;
                await using var pump = new ControllerInputPump(physical, output, rumble, motion, owner.performance, settings,
                    calibration, PublishInput, RememberConnection, mode: session.Mode, grip: grip,
                    getScreenshotRequest: owner.GetScreenshotRequest);
                owner.inputPump = pump;
                await RunInputAsync(pump, reportCharacteristic, companionReport, motionInput, command, response, preference);
            } finally {
                physical.End("输入会话已结束");
                owner.motion = null; owner.inputPump = null;
                output.InputForwarded -= owner.performance.RecordForward;
                if (rumble is not null) {
                    output.RumbleChanged -= XboxFeedback;
                    if (output is ViiperGamepad native) native.NativeHaptics -= NativeFeedback;
                    await rumble.DisposeAsync();
                    hapticWork = rumble.WhenSettled;
                    if (!hapticWork.IsCompleted) AppLog.Write("warn", "蓝牙震动写入尚未结束，重连前须等待该请求完成");
                    var statistics = rumble.Status;
                    string motors = enhanced ? "PlayStation 兼容反馈" : "XInput 反馈";
                    AppLog.Write("info", $"本次震动 · {motors} {statistics.Feedback} 次 · 写入 {statistics.Writes} 次 · 合并 {statistics.Coalesced} 次 · 最慢写入 {statistics.MaxWriteMilliseconds:F1} ms");
                    if (output is ViiperGamepad nativeOutput) AppLog.Write("info", nativeOutput.FeedbackSummary);
                    if (session.Mode is GameOutputMode.Switch2Pro or GameOutputMode.DualSenseExperimental) {
                        string source = session.Mode == GameOutputMode.Switch2Pro ? "Nintendo HD" : "PlayStation 转 HD";
                        AppLog.Write("info", $"{source} 非静音包 · 已写入 {statistics.NintendoWritten} · 过期或超限 {statistics.NintendoDropped} · 停止时取消 {statistics.NintendoCancelled}");
                    }
                }
                owner.haptics = null; owner.hapticMessage = "连接手柄后可测试震动";
                Interlocked.Exchange(ref owner.nativeHapticAt, 0);
            }
        }

        private HapticSession? OpenFeedback(IGameOutput output, GattCharacteristic? vibration,
            GattCharacteristic? leftVibration, GameOutputMode mode)
        {
            static bool Writable(GattCharacteristic? c) => c?.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse) == true;
            if (!output.FeedbackAvailable || (!Writable(vibration) && !Writable(leftVibration))) {
                owner.hapticMessage = vibration is null ? "手柄未提供震动通道，按键连接可继续使用" :
                    !output.FeedbackAvailable ? "游戏震动回调不可用，按键连接可继续使用" : "手柄震动通道不可写入，按键连接可继续使用";
                AppLog.Write("warn", owner.hapticMessage);
                return null;
            }
            AppLog.Write("info", "游戏震动反馈已注册 · 独立 BLE 写入 · 保留主机配对");
            return new HapticSession(async (packet, cancellationToken) => {
                if (physical.TransportLost) return;
                cancellationToken.ThrowIfCancellationRequested();
                if (!physical.IsOpen) packet = HapticProtocol.EncodeBluetooth(default, packet[1], 1);
                if (grip == ControllerGrip.Pro) await WriteAsync(vibration!, packet, cancellationToken);
                else {
                    var primary = Writable(vibration) ? WriteAsync(vibration!,
                        JoyConSession.Rumble(packet, left: false), cancellationToken) : Task.CompletedTask;
                    var secondary = Writable(leftVibration) ? WriteAsync(leftVibration!,
                        JoyConSession.Rumble(packet, left: true), cancellationToken) : Task.CompletedTask;
                    await Task.WhenAll(primary, secondary);
                }
            }, settings.RumbleEnabled, settings.RumbleStrength, text => AppLog.Write("warn", text),
                nintendo: mode == GameOutputMode.Switch2Pro, dualSense: mode == GameOutputMode.DualSenseExperimental);

            static async Task WriteAsync(GattCharacteristic channel, byte[] bytes, CancellationToken cancellationToken)
            {
                using var writer = new DataWriter(); writer.WriteBytes(bytes);
                var operation = channel.WriteValueAsync(writer.DetachBuffer(), GattWriteOption.WriteWithoutResponse);
                // A token passed to AsTask can complete the projection while Windows
                // is still writing. Keep the actual operation as the reconnect fence.
                var task = operation.AsTask();
                using var registration = cancellationToken.Register(() => {
                    try { operation.Cancel(); } catch (Exception) { }
                });
                var result = await task.ConfigureAwait(false);
                if (result != GattCommunicationStatus.Success) throw new IOException("蓝牙震动写入失败：" + result);
            }
        }

        private void PublishInput(ControllerInput? value, bool unavailable, bool snapshot)
        {
            owner.batteryUnavailable = unavailable;
            owner.batteryIsSnapshot = snapshot;
            owner.input = value;
        }

        private void RememberConnection()
        {
            AppLog.Write("info", "已收到首份输入报告，实时检测已开始");
            try {
                if (grip == ControllerGrip.Pro) settings.RememberConnection(mac, preferenceRevision);
                else settings.RememberJoyCons(mac, FormatAddress(companion!.BluetoothAddress));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                owner.ReportAddressSaveFailure(error);
            }
        }

        private void SaveMotionCalibration(bool force = false)
        {
            if (motion?.TakeCalibration(force) is not { } bias) return;
            try {
                settings.SaveCalibration(mac, bias, grip);
                motion.MarkCalibrationSaved(true);
                AppLog.Write("info", "体感静止零点已保存到本机，未写入手柄");
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                motion.MarkCalibrationSaved(false);
                AppLog.Write("warn", "体感校准未能保存：" + error.Message);
            }
        }

        private async Task RunInputAsync(ControllerInputPump pump, GattCharacteristic reportCharacteristic,
            GattCharacteristic? companionReport, GattCharacteristic? motionInput, GattCharacteristic command, GattCharacteristic response, ConnectionPreference preference)
        {
            var token = Token;
            void Received(GattCharacteristic sender, GattValueChangedEventArgs args)
            {
                long at = Stopwatch.GetTimestamp();
                if (!physical.IsOpen) return;
                try {
                    var data = ReadBuffer(args.CharacteristicValue);
                    if (sender.Uuid == JoyLeftUuid && companionReport is not null) pump.ReceiveCompanion(data, at);
                    else pump.ReceiveNative(data, at);
                }
                catch (Exception error) {
                    physical.End("输入读取失败", error: error);
                    AppLog.Write("error", "输入读取失败：" + error.Message);
                }
            }
            BluetoothMotion? motionConnection = null;
            try {
                if (companionReport is not null) {
                    companionReport.ValueChanged += Received;
                    var other = await lane.RunAsync("订阅左手柄输入", () => companionReport.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify), token, 10);
                    if (other != GattCommunicationStatus.Success) throw new IOException($"无法订阅左手柄输入（{other}）");
                }
                reportCharacteristic.ValueChanged += Received;
                Stage("订阅手柄输入");
                var subscribed = await lane.RunAsync("订阅原按键通知", () => reportCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify), token, 10);
                if (subscribed != GattCommunicationStatus.Success) throw new InvalidOperationException($"无法订阅手柄输入（{subscribed}）");
                physical.ArmInputDeadline();
                Stage("等待首份输入");
                AppLog.Write("info", $"蓝牙与 {owner.OutputName} 输出已连接，未写入配对资料");
                if (motion is not null) {
                    if (motionInput is null) motion.Unavailable("这只手柄未提供体感通道，按键与震动可继续使用。");
                    else motionConnection = await BluetoothMotion.StartAsync(motionInput, reportCharacteristic,
                        command, response, motion, pump, lane, physical, token);
                }
                var primary = physical.Source == InputReportSource.Common ? motionInput! : reportCharacteristic;
                await WaitForDisconnectAsync(pump, primary, companionReport, preference);
            } finally {
                pump.Stop();
                try { reportCharacteristic.ValueChanged -= Received; } catch (Exception) { }
                if (companionReport is not null) try { companionReport.ValueChanged -= Received; } catch (Exception) { }
                SaveMotionCalibration(force: true);
                if (motionConnection is not null) await motionConnection.DisposeAsync();
                if (!physical.TransportLost && lane.IsUsable) {
                    try { await lane.RunAsync("清理原按键通知", () => reportCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.None), CancellationToken.None, 2); }
                    catch (Exception error) { AppLog.Write("warn", "原按键通知清理未完成：" + error.Message); }
                }
                if (companionReport is not null && !physical.TransportLost && lane.IsUsable) {
                    try { await lane.RunAsync("清理左手柄通知", () => companionReport.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.None), CancellationToken.None, 2); }
                    catch (Exception error) { AppLog.Write("warn", "左手柄通知清理未完成：" + error.Message); }
                }
                LogSession(pump);
            }
        }

        private async Task WaitForDisconnectAsync(ControllerInputPump pump, GattCharacteristic primary, GattCharacteristic? companionReport, ConnectionPreference preference)
        {
            var token = Token;
            bool stalled = false;
            (bool Charging, bool External)? power = null;
            while (physical.IsOpen) {
                await Task.Delay(250, token);
                // A link-close event can arrive during Delay. Never start another GATT
                // request or accept a callback on that expired session.
                token.ThrowIfCancellationRequested();
                if (!physical.IsOpen) break;
                SaveMotionCalibration();
                bool receiving = pump.Receiving;
                if (receiving && owner.input is { } state && !owner.batteryUnavailable && !owner.batteryIsSnapshot &&
                    power != (state.IsCharging, state.HasExternalPower)) {
                    power = (state.IsCharging, state.HasExternalPower);
                    AppLog.Write("info", $"手柄电源：{state.BatteryPercent}% · {(state.IsCharging ? "正在充电" : state.HasExternalPower ? "已接电源，未充电" : "电池供电")}");
                }
                var health = physical.Snapshot;
                preference.Observe(health, owner.performance);
                token.ThrowIfCancellationRequested();
                if (!receiving && !stalled && health.Reports > 0) {
                    stalled = true;
                    AppLog.Write("warn", $"输入断流 · 通道 {health.Source} · 最后有效输入距今 {health.LastInputAgeSeconds:F2} 秒 · 累计 {health.Reports} 份 · 最近窗口 {owner.performance.Snapshot.Hertz:F1} Hz");
                } else if (receiving && stalled) {
                    stalled = false;
                    AppLog.Write("info", $"真实输入已恢复 · 通道 {health.Source} · 累计 {health.Reports} 份");
                }
                long total = health.Reports;
                if (total == 0 && physical.NextAction == InputStreamAction.Stop)
                    throw new IOException("蓝牙已连接，但未收到手柄输入。请重试连接，并再次长按 SYNC。");
                if (!receiving && physical.NextAction == InputStreamAction.Recover) {
                    Stage("恢复手柄输入");
                    owner.Publish(ConnectionPhase.WaitingForInput, "输入中断，正在尝试恢复；请操作按键或摇杆…", mac, 0, total);
                    if (preference.ReleaseForRecovery()) AppLog.Write("info", "已释放本会话的连接参数请求，由系统决定连接参数");
                    await RecoverAsync(pump, primary, companionReport, health.Source);
                    continue;
                }
                if (!receiving && total > 0 && physical.NextAction == InputStreamAction.Stop)
                    throw new IOException("手柄输入再次中断，已结束本次连接。请重新长按 SYNC；反复出现时请检查蓝牙驱动和无线干扰。");
                double hertz = owner.performance.Snapshot.Hertz;
                owner.Publish(receiving ? ConnectionPhase.Connected : ConnectionPhase.WaitingForInput,
                    receiving ? "已连接到 PC，可以开始游戏" : total == 0 ? "蓝牙已建立，正在等待手柄输入…" : "输入暂时中断，请操作按键或摇杆，正在等待恢复…", mac, receiving ? hertz : 0, total);
                if (receiving) attempt.Stage = "接收游戏输入";
            }
            token.ThrowIfCancellationRequested();
        }

        private async Task RecoverAsync(ControllerInputPump pump, GattCharacteristic primary, GattCharacteristic? companionReport, InputReportSource source)
        {
            async Task SetNotification(bool enabled, CancellationToken ct) {
                string step = (enabled ? "Notify 重新订阅 " : "None 停用通知 ") + source;
                if (await lane.RunAsync(step, () => primary.WriteClientCharacteristicConfigurationDescriptorAsync(
                    enabled ? GattClientCharacteristicConfigurationDescriptorValue.Notify : GattClientCharacteristicConfigurationDescriptorValue.None), ct) != GattCommunicationStatus.Success)
                    throw new IOException(step + "失败");
                if (companionReport is not null && await lane.RunAsync(step + " 左手柄", () =>
                    companionReport.WriteClientCharacteristicConfigurationDescriptorAsync(enabled ?
                        GattClientCharacteristicConfigurationDescriptorValue.Notify : GattClientCharacteristicConfigurationDescriptorValue.None), ct)
                        != GattCommunicationStatus.Success) throw new IOException(step + " 左手柄失败");
                AppLog.Write("info", "GATT 已确认：" + step);
            }
            bool recovered;
            try {
                recovered = await pump.RecoverAsync(ct => SetNotification(false, ct), ct => SetNotification(true, ct), TimeSpan.FromSeconds(2));
            } catch (OperationCanceledException) when (Token.IsCancellationRequested) { throw; }
            catch (Exception error) {
                AppLog.Write("warn", "输入恢复未完成 · " + physical.Snapshot.Recovery + " · " + error);
                throw new IOException("蓝牙输入恢复失败。请重新长按 SYNC 连接，并检查蓝牙驱动或其他连接工具。", error);
            }
            if (!recovered) throw new IOException("通知已重新订阅，但手柄仍未恢复输入。请重试连接，并检查蓝牙驱动或其他连接工具。");
            AppLog.Write("info", "输入恢复成功：已收到重新订阅后的有效首帧 · " + physical.Snapshot.Source);
        }

        private void LogSession(ControllerInputPump pump)
        {
            var finalHealth = physical.Snapshot;
            long count = finalHealth.Reports;
            AppLog.Write("info", $"本次输入：{count} 份 · 整段平均 {count/Math.Max(clock.Elapsed.TotalSeconds,.001):F1} Hz（含断流等待） · {pump.Summary}");
            AppLog.Write("info", $"输入会话结束 · 原报告 {finalHealth.NativeReports} / 公共报告 {finalHealth.CommonReports} · 最后输入距今 {finalHealth.LastInputAgeSeconds:F2} 秒 · 最大间隔 {finalHealth.LongestGapMilliseconds:F1} ms · 恢复：{finalHealth.Recovery} · GATT 未确认阶段：{lane.FailedStage ?? "无"}");
            var timing = owner.performance.Snapshot;
            if (timing.Samples > 0)
                AppLog.Write("info", $"本机转发最近 2 秒：中位 {timing.ForwardMedianMilliseconds:F2} ms · P95 {timing.ForwardP95Milliseconds:F2} ms · {timing.Samples} 样本（不含无线及游戏延迟）");
        }
    }

    private static async Task<StickCalibration[]> ReadCalibrationsAsync(GattCharacteristic command, GattCharacteristic response, InputStreamSession physical, GattOperationLane lane, CancellationToken token, bool singleStick)
    {
        TaskCompletionSource<byte[]>? pending = null;
        void Received(GattCharacteristic sender, GattValueChangedEventArgs args) {
            if (!physical.IsOpen) return;
            try {
                var data = ReadBuffer(args.CharacteristicValue);
                if (data.Length >= 8 && data[0] == 2 && data[1] == 1 && data[3] == 4) pending?.TrySetResult(data);
            } catch (Exception error) { pending?.TrySetException(error); }
        }
        response.ValueChanged += Received;
        try {
            if (await lane.RunAsync("订阅校准响应通知", () => response.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify), token, 10) != GattCommunicationStatus.Success)
                throw new InvalidOperationException("无法读取摇杆校准数据");
            async Task<byte[]> Read(uint address) {
                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                using var writer = new DataWriter();
                writer.WriteBytes(ControllerProtocol.CalibrationReadRequest(address));
                if (await lane.RunAsync("读取摇杆校准请求", () => command.WriteValueAsync(writer.DetachBuffer(), GattWriteOption.WriteWithoutResponse), token, 5) != GattCommunicationStatus.Success)
                    throw new IOException("手柄校准读取请求失败");
                return ControllerProtocol.ParseCalibrationResponse(await pending.Task.WaitAsync(TimeSpan.FromSeconds(4), token), address);
            }
            var values = new List<StickCalibration>();
            foreach (var (user, factory) in new[] { ControllerProtocol.CalibrationSlots(false), ControllerProtocol.CalibrationSlots(true) }) {
                var calibration = ControllerProtocol.ParseCalibration(await Read(user)) ?? ControllerProtocol.ParseCalibration(await Read(factory));
                values.Add(calibration ?? throw new InvalidDataException("手柄没有有效的摇杆校准数据"));
                if (singleStick) break; // Both Joy-Con 2 models store their only stick in slot one.
            }
            return values.ToArray();
        } finally {
            pending = null;
            try { response.ValueChanged -= Received; } catch (Exception) { }
            if (!physical.TransportLost && lane.IsUsable) {
                try { await lane.RunAsync("清理校准通知", () => response.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.None), CancellationToken.None, 2); }
                catch (Exception error) { AppLog.Write("warn", "校准通知清理未完成：" + error.Message); }
            }
        }
    }

    private sealed class ServiceCollection(IReadOnlyList<GattDeviceService> services) : IDisposable
    {
        public void Dispose() { foreach (var service in services) service.Dispose(); }
    }
}
