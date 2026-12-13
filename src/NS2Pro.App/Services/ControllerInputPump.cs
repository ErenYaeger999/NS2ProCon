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
    private readonly Action<ControllerInput?, bool, bool> publish;
    private readonly Action remember;
    private readonly Func<long> timestamp;
    private readonly object gate = new();
    private readonly Task watchdog;
    private Task? firstInput;
    private bool stopped;
    private RearButtonCapture? capture;
    private bool suppressUntilRelease;
    private long captureFrom;
    private ControllerInput? current, recentPress;
    private long pressedAt, lastAt;
    private byte? powerInfo;
    private int seenRight, seenLeft, seenExtra;
    private double leftTravel, rightTravel;

    public ControllerInputPump(InputStreamSession physical, IGameOutput output, HapticSession? rumble,
        MotionSession? motion, InputPerformance performance, AppSettings settings, StickCalibration[] calibration,
        Action<ControllerInput?, bool, bool> publish, Action remember, Func<long>? timestamp = null, GameOutputMode? mode = null)
    {
        this.mode = mode ?? settings.RequestedOutput;
        this.physical = physical; this.output = output; this.rumble = rumble; this.motion = motion;
        this.performance = performance; this.settings = settings; this.calibration = calibration;
        this.publish = publish; this.remember = remember;
        this.timestamp = timestamp ?? Stopwatch.GetTimestamp;
        watchdog = WatchAsync();
    }

    public ControllerInput? RecentPress {
        get { lock (gate) return physical.Receiving && physical.IsRecent(pressedAt) ? recentPress : null; }
    }

    public bool Receiving {
        get { lock (gate) return current is not null && physical.Receiving; }
    }

    public string Summary => $"R={seenRight:X2} L={seenLeft:X2} Extra={seenExtra:X2} · 摇杆最大行程 {leftTravel:P0}/{rightTravel:P0}";

    internal RearButtonCapture? BeginRearButtonCapture()
    {
        lock (gate) {
            if (capture is not null || !Receiving) return null;
            ResetOutput();
            if (!physical.IsOpen) return null;
            rumble?.SetInputAvailable(false);
            recentPress = null;
            suppressUntilRelease = true;
            captureFrom = timestamp();
            return capture = new(CancelCapture);
        }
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
            var input = settings.GetInputSettings(mode);
            var decoded = ControllerProtocol.Decode(packet, calibration[0], calibration[1], input.Layout, input.Deadzone, input.Rear);
            if (!physical.Record(InputReportSource.Native, at)) return;
            powerInfo = packet[1];
            Forward(decoded, at);
        }
    }

    // FD2 can carry motion only, or both motion and buttons. Validate sequence
    // before the split. Invalid sensor data cannot suppress a valid button.
    public bool ReceiveCommon(byte[] packet, long at)
    {
        lock (gate) {
            if (!physical.AcceptCommonReport(packet, at)) return false;
            if (physical.Source == InputReportSource.Common) {
                var input = settings.GetInputSettings(mode);
                var decoded = ControllerProtocol.DecodeCommon(packet, calibration[0], calibration[1], input.Layout,
                    input.Deadzone, powerInfo.GetValueOrDefault(), input.Rear);
                if (!physical.Record(InputReportSource.Common, at)) return false;
                return Forward(decoded, at, packet);
            }
            if (!Receiving || motion?.Submit(packet, at) != true) return false;
            if (!suppressUntilRelease) output.UpdateMotion(motion.Output);
            return true;
        }
    }

    private bool Forward(ControllerInput decoded, long at, byte[]? common = null)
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
            if (capture is null && RearButtonCapture.Released(decoded)) suppressUntilRelease = false;
        }
        if (!suppressUntilRelease) {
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
        publish(decoded, powerInfo is null, physical.Source == InputReportSource.Common);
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
        current = recentPress = null;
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
