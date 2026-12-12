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
    private readonly HapticSession? rumble;
    private readonly MotionSession? motion;
    private readonly InputPerformance performance;
    private readonly AppSettings settings;
    private readonly StickCalibration[] calibration;
    private readonly Action<ControllerInput?, bool, bool> publish;
    private readonly Action remember;
    private readonly object gate = new();
    private readonly Task watchdog;
    private Task? firstInput;
    private bool stopped;
    private ControllerInput? current, recentPress;
    private long pressedAt, lastAt;
    private byte? powerInfo;
    private int seenRight, seenLeft, seenExtra;
    private double leftTravel, rightTravel;

    public ControllerInputPump(InputStreamSession physical, IGameOutput output, HapticSession? rumble,
        MotionSession? motion, InputPerformance performance, AppSettings settings, StickCalibration[] calibration,
        Action<ControllerInput?, bool, bool> publish, Action remember)
    {
        this.physical = physical; this.output = output; this.rumble = rumble; this.motion = motion;
        this.performance = performance; this.settings = settings; this.calibration = calibration;
        this.publish = publish; this.remember = remember;
        watchdog = WatchAsync();
    }

    public ControllerInput? RecentPress {
        get { lock (gate) return physical.Receiving && physical.IsRecent(pressedAt) ? recentPress : null; }
    }

    public bool Receiving {
        get { lock (gate) return current is not null && physical.Receiving; }
    }

    public string Summary => $"R={seenRight:X2} L={seenLeft:X2} Extra={seenExtra:X2} · 摇杆最大行程 {leftTravel:P0}/{rightTravel:P0}";

    public void ReceiveNative(byte[] packet, long at)
    {
        lock (gate) {
            if (!physical.Accepts(InputReportSource.Native)) return;
            var decoded = ControllerProtocol.Decode(packet, calibration[0], calibration[1], settings.Layout, settings.Deadzone);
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
                var decoded = ControllerProtocol.DecodeCommon(packet, calibration[0], calibration[1], settings.Layout,
                    settings.Deadzone, powerInfo.GetValueOrDefault());
                if (!physical.Record(InputReportSource.Common, at)) return false;
                Forward(decoded, at);
            }
            if (!Receiving || motion?.Submit(packet, at) != true) return false;
            output.UpdateMotion(motion.Output);
            return true;
        }
    }

    private void Forward(ControllerInput decoded, long at)
    {
        if (current is not null && Stopwatch.GetElapsedTime(lastAt, at).TotalSeconds > 1) Clear();
        if (!physical.IsOpen) return;
        performance.RecordReport(at);
        try { output.Update(decoded.Xbox, at); }
        catch (Exception error) { physical.End("游戏输入输出异常", error: error); throw; }
        rumble?.SetInputAvailable(motion?.Status.Calibrating != true);
        // A held trigger must not hide a short face-button tap between UI ticks.
        static int Keys(ControllerInput? state) => state is null ? 0 :
            state.RightButtons | (state.LeftButtons << 8) | (state.ExtraButtons << 16);
        int keys = Keys(decoded);
        if (keys != 0 && ((keys & ~Keys(current)) != 0 || keys == Keys(recentPress) || !physical.IsRecent(pressedAt))) {
            recentPress = decoded; pressedAt = at;
        }
        current = decoded; lastAt = at;
        seenRight |= decoded.RightButtons; seenLeft |= decoded.LeftButtons; seenExtra |= decoded.ExtraButtons;
        static double Length(Stick value) => Math.Sqrt(value.X * value.X + value.Y * value.Y);
        leftTravel = Math.Max(leftTravel, Length(decoded.UnfilteredLeft));
        rightTravel = Math.Max(rightTravel, Length(decoded.UnfilteredRight));
        publish(decoded, powerInfo is null, physical.Source == InputReportSource.Common);
        firstInput ??= Task.Run(remember);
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
            output.UpdateMotion(motion.Output);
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
        current = recentPress = null;
        publish(null, powerInfo is null, physical.Source == InputReportSource.Common);
        rumble?.SetInputAvailable(false);
        motion?.Clear("等待按键输入恢复后重新接收体感…");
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
