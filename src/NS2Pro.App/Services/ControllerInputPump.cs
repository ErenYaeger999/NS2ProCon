using System.Diagnostics;
using NS2Pro.Core;

namespace NS2Pro.App.Services;

/// <summary>
/// The only writer of game input for one physical connection. The watchdog
/// starts before subscription and never waits for a GATT request or a file save.
/// </summary>
internal sealed class ControllerInputPump : IAsyncDisposable
{
    private readonly InputStreamSession physical;
    private readonly IGameOutput output;
    private readonly GameOutputMode mode;
    private readonly HapticSession? rumble;
    private readonly MotionSession? motion;
    private readonly InputPerformance performance;
    private readonly AppSettings settings;
    private readonly StickCalibration[] calibration;
    private readonly JoyConSession? joy;
    internal (int? Left, int? Right) Batteries { get { lock (gate) return (joy?.LeftBattery, joy?.RightBattery); } }
    private readonly Action<ControllerInput?, bool, bool> publish;
    private readonly Action remember;
    private readonly Func<Action?>? getScreenshotRequest;
    private readonly Func<long> timestamp;
    private readonly object gate = new();
    private readonly Task watchdog;
    private Task? firstInput;
    private bool stopped;
    private RearButtonCapture? capture;
    private MacroCapture? macroCapture;
    private readonly RearMacroPlayer macros = new();
    private bool suppressUntilRelease;
    private bool localScreenshot;
    private long captureFrom;
    private ControllerInput? current, recentPress;
    private long pressedAt, lastAt;
    private byte? powerInfo;
    private int seenRight, seenLeft, seenExtra;
    private double leftTravel, rightTravel;

    public ControllerInputPump(InputStreamSession physical, IGameOutput output, HapticSession? rumble,
        MotionSession? motion, InputPerformance performance, AppSettings settings, StickCalibration[] calibration,
        Action<ControllerInput?, bool, bool> publish, Action remember, Func<long>? timestamp = null, GameOutputMode? mode = null,
        ControllerGrip grip = ControllerGrip.Pro, Func<Action?>? getScreenshotRequest = null)
    {
        if (grip != ControllerGrip.Pro) joy = new JoyConSession(calibration[0], calibration[1]);
        this.mode = mode ?? settings.RequestedOutput;
        this.physical = physical; this.output = output; this.rumble = rumble; this.motion = motion;
        this.performance = performance; this.settings = settings; this.calibration = calibration;
        this.publish = publish; this.remember = remember;
        this.getScreenshotRequest = getScreenshotRequest;
        this.timestamp = timestamp ?? Stopwatch.GetTimestamp;
        watchdog = WatchAsync();
    }

    public ControllerInput? RecentPress {
        get { lock (gate) return physical.Receiving && physical.IsRecent(pressedAt) ? recentPress : null; }
    }

    public bool Receiving {
        get { lock (gate) return current is not null && physical.Receiving && (joy is null || joy.Ready(timestamp())); }
    }

    public string Summary => $"R={seenRight:X2} L={seenLeft:X2} Extra={seenExtra:X2} · 摇杆最大行程 {leftTravel:P0}/{rightTravel:P0}";

    private bool PrepareCapture()
    {
        if (joy is not null || capture is not null || macroCapture is not null || !Receiving) return false;
        macros.Reset();
        ResetOutput();
        if (!physical.IsOpen) return false;
        rumble?.SetInputAvailable(false);
        recentPress = null;
        suppressUntilRelease = true;
        captureFrom = timestamp();
        return true;
    }

    internal MacroCapture? BeginMacroCapture()
    {
        lock (gate) return PrepareCapture() ? macroCapture = new(CloseMacroCapture) : null;
    }

    private MacroStep[] CloseMacroCapture(MacroCapture pending, bool save)
    {
        lock (gate) {
            if (macroCapture != pending) return [];
            macroCapture = null;
            captureFrom = timestamp();
            return pending.Complete(save && Receiving, captureFrom);
        }
    }

    internal RearButtonCapture? BeginRearButtonCapture()
    {
        lock (gate) return PrepareCapture() ? capture = new(CancelCapture) : null;
    }

    private void CancelCapture(RearButtonCapture pending)
    {
        lock (gate) {
            if (capture == pending) FinishCapture(RearButtonTarget.None);
        }
    }

    private void FinishCapture(RearButtonTarget target)
    {
        if (capture is null) return;
        // A callback queued before cancellation must not count as the fresh release
        // needed to resume after cancellation, input loss or a channel handover.
        if (target == RearButtonTarget.None) captureFrom = timestamp();
        capture.Complete(target);
        capture = null;
    }

    public void ReceiveNative(byte[] packet, long at)
    {
        lock (gate) {
            if (!physical.Accepts(InputReportSource.Native)) return;
            if (joy is not null) { ReceiveJoy(joy.PrimaryReport, packet, at); return; }
            var input = settings.GetProSettings(mode);
            var decoded = ControllerProtocol.Decode(packet, calibration[0], calibration[1], input.Layout, input.Deadzone, input.Rear);
            if (!physical.Record(InputReportSource.Native, at)) return;
            powerInfo = packet[1];
            Forward(decoded, at, layout: input.Layout, gl: input.GL, gr: input.GR);
        }
    }

    public void ReceiveCompanion(byte[] packet, long at)
    {
        lock (gate) {
            // The left half stays on 0x07 even if the right half switched to FD2.
            if (joy is not null && physical.Accepts(physical.Source)) ReceiveJoy(7, packet, at);
        }
    }

    private bool ReceiveJoy(byte report, byte[] packet, long at)
    {
        if (!physical.CanBuffer(at)) return false;
        var input = settings.GetInputSettings(mode);
        // A stale half can return between watchdog ticks. A button in that first
        // complete pair is an initial state, even if the other half stayed live.
        bool continuous = joy!.Ready(at);
        var decoded = joy.Submit(report, packet, at, input.Layout, input.Deadzone);
        if (decoded is null || !physical.Record(physical.Source, at)) return false;
        return Forward(decoded, at, report == 5 ? packet : null, continuous);
    }

    // FD2 can carry motion only, or both motion and buttons. Validate sequence
    // before the split. Invalid sensor data cannot suppress a valid button.
    public bool ReceiveCommon(byte[] packet, long at)
    {
        lock (gate) {
            if (!physical.AcceptCommonReport(packet, at)) return false;
            if (physical.Source == InputReportSource.Common) {
                if (joy is not null) return ReceiveJoy(5, packet, at);
                var input = settings.GetProSettings(mode);
                var decoded = ControllerProtocol.DecodeCommon(packet, calibration[0], calibration[1], input.Layout,
                    input.Deadzone, powerInfo.GetValueOrDefault(), input.Rear);
                if (!physical.Record(InputReportSource.Common, at)) return false;
                return Forward(decoded, at, packet, layout: input.Layout, gl: input.GL, gr: input.GR);
            }
            if (!Receiving || motion?.Submit(packet, at) != true) return false;
            if (!suppressUntilRelease) output.UpdateMotion(motion.Output);
            return true;
        }
    }

    private ControllerInput RouteTouchpad(ControllerInput input, bool continuous)
    {
        if (mode != GameOutputMode.DualSenseExperimental || !continuous || current is null ||
            !ControllerProtocol.IsPressed("C", input)) return input;
        // Bind on a fresh edge only. Reconnecting or changing the mapping mid-hold
        // must never trigger a second action.
        var action = ControllerProtocol.IsPressed("C", current) ? current.Touchpad : settings.TouchpadC;
        return action == TouchpadAction.None ? input : input with { Touchpad = action };
    }

    private ControllerInput RouteScreenshot(ControllerInput input, bool continuous)
    {
        const byte button = 2;
        if (getScreenshotRequest is null || (input.ExtraButtons & button) == 0) return input;
        if (current is null || !continuous || (current.ExtraButtons & button) == 0) {
            // Route the entire hold once. A busy queue or a preference change
            // must not turn a local press into a second press in the game.
            localScreenshot = false;
            try {
                if (getScreenshotRequest() is { } request) {
                    localScreenshot = true;
                    if (current is not null && continuous) request();
                }
            } catch (Exception) { /* Optional screenshot failures must never terminate BLE input. */ }
        }
        // Physical labels use ExtraButtons. Only the Nintendo output needs filtering.
        return localScreenshot ? input with { NintendoButtons = input.NintendoButtons & ~((uint)button << 16) } : input;
    }

    private bool Forward(ControllerInput decoded, long at, byte[]? common = null, bool continuous = true,
        ButtonLayout layout = ButtonLayout.Labels, RearMacro? gl = null, RearMacro? gr = null)
    {
        if (current is not null && Stopwatch.GetElapsedTime(lastAt, at).TotalSeconds > 1) Clear();
        if (!physical.IsOpen) return false;
        // Clear the previous epoch before accepting this report's IMU. The output
        // writer must not see new buttons paired with the preceding gyro sample.
        bool sampled = common is not null && motion?.Submit(common, at) == true;
        performance.RecordReport(at);
        if (suppressUntilRelease && at >= captureFrom) {
            if (capture is not null) {
                var selected = capture.Observe(decoded);
                if (selected != RearButtonTarget.None)
                    FinishCapture(physical.Receiving ? selected : RearButtonTarget.None);
            }
            macroCapture?.Observe(decoded, at);
            if (capture is null && macroCapture is null && RearButtonCapture.Released(decoded)) suppressUntilRelease = false;
        }
        if (!suppressUntilRelease) {
            if (joy is null) decoded = macros.Apply(decoded, layout, gl, gr, at);
            decoded = RouteTouchpad(decoded, continuous);
            decoded = RouteScreenshot(decoded, continuous);
            try { output.UpdateInput(decoded, sampled ? motion!.Output : null, at); }
            catch (Exception error) { physical.End("游戏输入输出异常", error: error); throw; }
            rumble?.SetInputAvailable(motion?.Status.Calibrating != true);
        } else decoded = decoded with { Xbox = default, NintendoButtons = 0 };
        // A held trigger must not hide a short face-button tap between UI ticks.
        static int Keys(ControllerInput? state) => state is null ? 0 :
            state.RightButtons | (state.LeftButtons << 8) | (state.ExtraButtons << 16);
        int keys = Keys(decoded);
        if (!suppressUntilRelease && keys != 0 && ((keys & ~Keys(current)) != 0 || keys == Keys(recentPress) || !physical.IsRecent(pressedAt))) {
            recentPress = decoded; pressedAt = at;
        }
        current = decoded; lastAt = at;
        seenRight |= decoded.RightButtons; seenLeft |= decoded.LeftButtons; seenExtra |= decoded.ExtraButtons;
        static double Length(Stick value) => Math.Sqrt(value.X * value.X + value.Y * value.Y);
        leftTravel = Math.Max(leftTravel, Length(decoded.UnfilteredLeft));
        rightTravel = Math.Max(rightTravel, Length(decoded.UnfilteredRight));
        publish(decoded, joy is null ? powerInfo is null : !joy.PowerKnown, physical.Source == InputReportSource.Common);
        firstInput ??= Task.Run(remember);
        return sampled;
    }

    public void Pause()
    {
        lock (gate) {
            physical.Pause();
            Clear();
        }
    }

    public void SelectCommon(bool common)
    {
        lock (gate) {
            physical.Select(common ? InputReportSource.Common : InputReportSource.Native);
            Clear();
        }
    }

    public void ClearMotion()
    {
        lock (gate) {
            motion?.Clear();
            output.UpdateMotion(null);
        }
    }

    public void PauseForCalibration()
    {
        lock (gate) {
            if (!physical.IsOpen || motion?.Status.Calibrating != true) return;
            rumble?.SetInputAvailable(false);
            if (!suppressUntilRelease) output.UpdateMotion(motion.Output);
        }
    }

    public Task<bool> RecoverAsync(Func<CancellationToken, Task> disable, Func<CancellationToken, Task> enable,
        TimeSpan firstInputTimeout) => physical.RecoverAsync(ct => {
            // The stream has already stopped admitting callbacks. Synchronize
            // with the last accepted frame before issuing None.
            lock (gate) Clear();
            return disable(ct);
        }, enable, firstInputTimeout);

    private void Clear()
    {
        FinishCapture(RearButtonTarget.None);
        if (macroCapture is not null) CloseMacroCapture(macroCapture, false);
        macros.Reset();
        current = recentPress = null;
        joy?.Reset();
        publish(null, powerInfo is null, physical.Source == InputReportSource.Common);
        rumble?.SetInputAvailable(false);
        motion?.Clear("等待按键输入恢复后重新接收体感…");
        ResetOutput();
    }

    private void ResetOutput()
    {
        try { output.Reset(); }
        catch (Exception error) { physical.End("清除游戏输入时输出已断开", error: error); }
    }

    private async Task WatchAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        try {
            while (await timer.WaitForNextTickAsync(physical.Token).ConfigureAwait(false)) {
                lock (gate) {
                    if (current is not null && !Receiving) Clear();
                }
            }
        } catch (OperationCanceledException) when (physical.Token.IsCancellationRequested) { }
        finally { Stop(); }
    }

    public void Stop()
    {
        physical.End("输入会话已结束");
        lock (gate) {
            if (stopped) return;
            stopped = true;
            Clear();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Stop();
        await watchdog.ConfigureAwait(false);
        if (firstInput is not null) await firstInput.ConfigureAwait(false);
    }
}
