using System.Runtime.InteropServices;
using System.Diagnostics;

namespace NS2Pro.Core;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct MotionVector(double X, double Y, double Z)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
    [System.Text.Json.Serialization.JsonIgnore]
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public static MotionVector operator +(MotionVector a, MotionVector b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static MotionVector operator -(MotionVector a, MotionVector b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static MotionVector operator /(MotionVector a, double b) => new(a.X / b, a.Y / b, a.Z / b);
}

// Axes use the SDL/PlayStation Y-up convention. Units are degrees/s and g, not HID integers.
public sealed record MotionState(MotionVector Gyroscope, MotionVector Acceleration, long ReceivedAt);
public sealed record MotionReading(uint Sequence, uint DeviceTimestamp, double Temperature,
    MotionVector Gyroscope, MotionVector Acceleration);
public sealed record MotionCalibrationProfile(string Address, MotionVector Bias);
public sealed record MotionStatus(bool Receiving, bool Calibrating, bool Calibrated, double Progress,
    string Message, MotionState? State, double Hertz, long Samples)
{
    public bool CalibrationSaved { get; init; }
    public bool CalibrationSaving { get; init; }
    public bool CalibrationSaveFailed { get; init; }
}

/// <summary>NS2 Pro BLE report 0x05 / FD2 facts. Report 0x09 has a different packed IMU format.</summary>
public static class MotionProtocol
{
    public static readonly Guid InputUuid = new("ab7de9be-89fe-49ad-828f-118f09df7fd2");
    public static unsafe MotionReading? Decode(ReadOnlySpan<byte> data, ControllerGrip grip = ControllerGrip.Pro)
    {
        fixed (byte* ptr = data) {
            if (RustCore.ns2p_motion(new(ptr, data.Length), grip, out var reading) == 0) return null;
            return new(reading.Sequence, reading.DeviceTimestamp, reading.Temperature, reading.Gyroscope, reading.Acceleration);
        }
    }

    public static byte[] FeatureRequest(byte subcommand) =>
        RustCore.Request(RustCore.Command.Feature, subcommand, nameof(subcommand));

    public static byte[] SelectReportRequest(byte report) =>
        RustCore.Request(RustCore.Command.Select, report, nameof(report));

    public static byte[] RestoreReportRequest(ControllerGrip grip) => grip == ControllerGrip.Pro
        ? SelectReportRequest(9) : RustCore.Request(RustCore.Command.RestoreJoy, RustCore.ns2p_report(grip), nameof(grip));

    public static byte[] StartPublicReportsRequest() => RustCore.Request(RustCore.Command.Start, 0, "");

    public static bool IsFresh(MotionState? state, long now) => state is not null &&
        RustCore.ns2p_fresh(state.ReceivedAt, now, Stopwatch.Frequency) != 0 &&
        state.Gyroscope.IsFinite && state.Acceleration.IsFinite;

    public static bool ValidCalibration(MotionVector bias) => RustCore.ns2p_valid_bias(in bias) != 0;
}

/// <summary>One physical session. No mouse output, resampling, aim curves or automatic moving calibration.</summary>
public sealed class MotionSession(MotionVector? savedBias = null, Func<long>? timestamp = null, ControllerGrip grip = ControllerGrip.Pro)
{
    public ControllerGrip Grip => grip;
    private readonly object gate = new();
    private readonly Func<long> now = timestamp ?? Stopwatch.GetTimestamp;
    private readonly long startedAt = timestamp?.Invoke() ?? Stopwatch.GetTimestamp();
    private readonly Queue<long> times = new();
    private RustCore.Tracker tracker = new() {
        Bias = savedBias is { } value && MotionProtocol.ValidCalibration(value) ? value : default
    };
    private bool calibrated = savedBias is { } initial && MotionProtocol.ValidCalibration(initial);
    private MotionState? state;
    private long samples;
    private bool Calibrating => tracker.Active != 0;
    private MotionVector? completed;
    private long calibrationVersion, savingVersion, nextSaveAttempt;
    private int saveFailures;
    private string message = "正在等待体感数据…";

    public unsafe bool Submit(ReadOnlySpan<byte> packet, long receivedAt)
    {
        lock (gate) {
            RustCore.MotionEvent result;
            fixed (byte* ptr = packet)
                result = RustCore.ns2p_submit(ref tracker, new(ptr, packet.Length), receivedAt, Stopwatch.Frequency, grip);
            if (result == RustCore.MotionEvent.Rejected) return false;
            if (!MotionProtocol.IsFresh(state, receivedAt)) times.Clear();
            samples++;
            times.Enqueue(receivedAt);
            while (times.Count > 512 || (times.Count > 1 && Stopwatch.GetElapsedTime(times.Peek(), receivedAt).TotalSeconds > 2))
                times.Dequeue();
            switch (result) {
                case RustCore.MotionEvent.Moving: message = "检测到移动，请将手柄静置在桌面上…"; break;
                case RustCore.MotionEvent.Progress: message = "正在校准，请保持手柄静止…"; break;
                case RustCore.MotionEvent.Unstable: message = "手柄还在晃动，请放稳后继续…"; break;
                case RustCore.MotionEvent.Timeout: message = "校准未完成，请将手柄放稳后重试；保留上次校准。"; break;
                case RustCore.MotionEvent.Completed:
                    completed = tracker.Bias; calibrated = true;
                    calibrationVersion++; saveFailures = 0; nextSaveAttempt = 0;
                    message = "校准完成 · 已应用本次静止零点";
                    break;
            }
            state = new(tracker.Gyroscope, tracker.Last.Acceleration, receivedAt);
            return true;
        }
    }

    public bool BeginCalibration()
    {
        lock (gate) {
            if (RustCore.ns2p_begin(ref tracker, now(), Stopwatch.Frequency) == 0) return false;
            message = "将手柄静置在桌面上，保持约 2 秒…";
            state = state! with { Gyroscope = default };
            return true;
        }
    }

    // Starting another calibration must not discard the last stable result. Keep it
    // until the writer acknowledges it, or a newer stable result supersedes it.
    public MotionVector? TakeCalibration(bool force = false)
    {
        lock (gate) {
            if (completed is null || savingVersion != 0 || (!force && (saveFailures >= 3 || now() < nextSaveAttempt))) return null;
            savingVersion = calibrationVersion;
            return completed;
        }
    }

    public void MarkCalibrationSaved(bool success)
    {
        lock (gate) {
            bool current = savingVersion != 0 && savingVersion == calibrationVersion;
            savingVersion = 0;
            if (!current) return;
            if (success) { completed = null; saveFailures = 0; }
            else {
                saveFailures++;
                nextSaveAttempt = now() + Stopwatch.Frequency * saveFailures;
            }
        }
    }

    public MotionState? Output { get { lock (gate) return MotionProtocol.IsFresh(state, now()) ? state : null; } }

    public MotionStatus Status
    {
        get { lock (gate) {
            bool receiving = MotionProtocol.IsFresh(state, now());
            if (!receiving && Calibrating) { RustCore.ns2p_cancel(ref tracker); message = "体感数据中断，校准已取消；保留上次校准。"; }
            double duration = times.Count < 2 ? 0 : Stopwatch.GetElapsedTime(times.Peek(), times.Last()).TotalSeconds;
            return new(receiving, Calibrating, calibrated, tracker.Progress,
                !receiving ? samples == 0 ? message == "正在等待体感数据…" && Stopwatch.GetElapsedTime(startedAt, now()).TotalSeconds > 3 ?
                    "尚未收到体感数据，按键与震动可继续使用；请断开后重试。" : message : "体感数据暂时中断，请重新连接手柄。" :
                    Calibrating || message.StartsWith("校准") ? message : calibrated ? "六轴已就绪 · 由游戏或 Steam 使用" : "六轴已就绪 · 首次使用建议静置校准",
                receiving ? state : null, receiving && duration > 0 ? (times.Count - 1) / duration : 0, samples) {
                CalibrationSaved = calibrated && completed is null,
                CalibrationSaving = savingVersion != 0 && savingVersion == calibrationVersion,
                CalibrationSaveFailed = saveFailures > 0 && savingVersion == 0
            };
        } }
    }

    public void Clear(string reason = "等待新的体感数据…")
    {
        lock (gate) { state = null; times.Clear(); tracker = new() { Bias = tracker.Bias }; message = reason; }
    }
    public void Unavailable(string reason) { lock (gate) { Clear(reason); samples = 0; } }
}
