using System.Diagnostics;

namespace NS2Pro.Core;

public sealed record HapticStatus(bool Ready, bool Enabled, bool Testing, bool Faulted, string Message,
    byte Low, byte High, long Feedback, long Writes, long Coalesced, double MaxWriteMilliseconds)
{
    public long NintendoWritten { get; init; }
    public long NintendoDropped { get; init; }
    public long NintendoCancelled { get; init; }
}

/// <summary>One writer and an explicit stop barrier per physical connection.</summary>
public sealed class HapticSession : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly SemaphoreSlim signal = new(0, 1);
    private readonly Func<byte[], CancellationToken, Task> write;
    private readonly Action<string>? warn;
    private readonly Task worker;
    private readonly StatefulOperationGate writeLane = new();
    private readonly NintendoHapticStream? nintendo;
    // Read after DisposeAsync. A caller deadline may finish before the native GATT operation.
    public Task WhenSettled => writeLane.WhenSettled;
    public string? FailedStage => writeLane.FailedStage;
    private long evaluations;
    public long Evaluations { get { lock (gate) return evaluations; } }
    private HapticFrame desired;
    private HapticFrame rich;
    private long richUntil;
    private long clickUntil;
    private HapticTest? test;
    private long testStarted, feedback, writes, coalesced;
    private bool enabled, inputAvailable, stopPending = true, stopping, faulted, dirty;
    private double strength, maxWriteMilliseconds;
    private byte low, high;
    private string message = "等待手柄输入";
    private const int IntervalMilliseconds = 15;

    public HapticSession(Func<byte[], CancellationToken, Task> write, bool enabled, double strength,
        Action<string>? warn = null, bool nintendo = false)
    {
        this.write = write; this.enabled = enabled; this.strength = HapticProtocol.FiniteUnit(strength);
        this.warn = warn;
        if (nintendo) this.nintendo = new();
        worker = Task.Run(RunAsync);
    }

    public HapticStatus Status { get { lock (gate) return new(!stopping && !faulted && inputAvailable,
        enabled, test.HasValue, faulted, faulted ? message : stopping ? "震动连接已释放" :
        !inputAvailable ? "等待手柄输入" : !enabled ? "震动已关闭" : test.HasValue ? "正在测试震动" : "游戏震动已就绪",
        low, high, feedback, writes, coalesced, maxWriteMilliseconds) {
            NintendoWritten = nintendo?.Written ?? 0,
            NintendoDropped = nintendo?.Dropped ?? 0,
            NintendoCancelled = nintendo?.Cancelled ?? 0
        }; } }

    public void SubmitXbox(byte lowMotor, byte highMotor)
    {
        lock (gate) {
            if (stopping || faulted) return;
            feedback++; low = lowMotor; high = highMotor;
            if (!enabled || strength == 0 || !inputAvailable || test.HasValue) return;
            if (dirty) coalesced++;
            desired = HapticProtocol.FromXbox(lowMotor, highMotor); dirty = true;
            if (desired.IsSilent && Stopwatch.GetTimestamp() >= richUntil) stopPending = true;
        }
        Wake();
    }

    public void SubmitRich(HapticFrame frame)
    {
        lock (gate) {
            if (stopping || faulted || !enabled || strength == 0 || !inputAvailable || test.HasValue) return;
            long now = Stopwatch.GetTimestamp();
            if (nintendo is null) {
                if (dirty) coalesced++;
                rich = frame;
                dirty = true;
            } else if (frame.IsSilent) {
                // A stop must survive an immediately following active packet. Repeated
                // zero updates while idle need no additional Bluetooth traffic.
                if (richUntil != 0 || clickUntil != 0) stopPending = true;
                nintendo.Clear();
                rich = default;
                richUntil = clickUntil = 0;
            } else {
                nintendo.Enqueue(frame, now);
                rich = default;
                clickUntil = 0;
            }
            if (nintendo is null || !frame.IsSilent) richUntil = now + Stopwatch.Frequency / 12;
        }
        Wake();
    }

    public void Configure(bool value, double gain)
    {
        lock (gate) {
            enabled = value; strength = HapticProtocol.FiniteUnit(gain);
            if (!enabled || strength == 0) ClearNoLock();
            dirty = true;
        }
        Wake();
    }

    public void SetInputAvailable(bool value)
    {
        lock (gate) {
            if (inputAvailable == value) return;
            inputAvailable = value;
            // Returning input must never resurrect an earlier connection/input epoch's effect.
            ClearNoLock();
        }
        Wake();
    }

    public bool BeginTest(HapticTest pattern)
    {
        if (!Enum.IsDefined(pattern)) return false;
        lock (gate) {
            if (stopping || faulted || !inputAvailable || !enabled || strength == 0) return false;
            ClearNoLock(); test = pattern; testStarted = Stopwatch.GetTimestamp();
        }
        Wake(); return true;
    }

    // A short confirmation may fill an idle gap. It never takes ownership of game feedback.
    public void ConfirmScreenshot()
    {
        lock (gate) {
            long now = Stopwatch.GetTimestamp();
            if (stopping || faulted || !inputAvailable || !enabled || strength == 0 || test.HasValue ||
                !desired.IsSilent || richUntil > now) return;
            clickUntil = now + Stopwatch.Frequency / 20;
        }
        Wake();
    }

    public void Stop()
    {
        lock (gate) ClearNoLock();
        Wake();
    }

    private void ClearNoLock()
    {
        nintendo?.Clear();
        desired = default; rich = default; richUntil = clickUntil = 0; test = null; stopPending = true; dirty = true;
    }

    private void Wake()
    {
        if (signal.CurrentCount != 0) return;
        try { signal.Release(); } catch (SemaphoreFullException) { }
    }

    private async Task WriteAsync(byte[] packet, string stage, int timeoutMilliseconds)
    {
        // The callback must return the real operation's completion, even after cancellation.
        // The lane owns the caller's deadline and observes a delayed failure or completion.
        using var request = new CancellationTokenSource();
        await writeLane.RunAsync(stage, async () => {
            await write(packet, request.Token).ConfigureAwait(false);
            return true;
        }, TimeSpan.FromMilliseconds(timeoutMilliseconds), CancellationToken.None, request.Cancel).ConfigureAwait(false);
    }

    private async Task RunAsync()
    {
        byte sequence = 0;
        bool lastActive = false;
        long lastSent = 0;
        try {
            using var clock = nintendo is null ? null : new NintendoHapticClock();
            bool lastPacket = false;
            while (true) {
                // Feedback may wake the loop, but cannot create parallel writes or defeat pacing.
                if (clock is not null) {
                    await clock.WaitAsync();
                    if (lastPacket) {
                        // A packet a fraction late must not cause an artificial stop
                        // in the middle of a waveform. A real stop bypasses this grace.
                        bool grace;
                        lock (gate) {
                            grace = !stopPending && nintendo!.Empty && Stopwatch.GetTimestamp() < richUntil;
                            if (grace) signal.Wait(0);
                        }
                        if (grace) await signal.WaitAsync(4);
                    }
                } else if (lastSent != 0) {
                    double left = IntervalMilliseconds - Stopwatch.GetElapsedTime(lastSent).TotalMilliseconds;
                    if (left > 0) await Task.Delay((int)Math.Ceiling(left));
                }
                HapticFrame frame;
                double gain;
                bool forceStop, finish;
                TimeSpan? silentWait = null;
                long sampledAt;
                lastPacket = false;
                lock (gate) {
                    evaluations++;
                    sampledAt = Stopwatch.GetTimestamp();
                    nintendo?.DiscardStale(sampledAt);
                    finish = stopping;
                    forceStop = stopPending || finish;
                    if (forceStop) { frame = default; stopPending = false; }
                    else if (test is { } pattern) {
                        var elapsed = Stopwatch.GetElapsedTime(testStarted, sampledAt);
                        if (elapsed >= HapticProtocol.TestDuration(pattern)) { test = null; desired = default; frame = default; }
                        else (frame, silentWait) = HapticProtocol.TestStep(pattern, elapsed);
                    } else if (enabled && inputAvailable && sampledAt < richUntil) {
                        if (nintendo is { Empty: false }) {
                            rich = nintendo.Take();
                            lastPacket = true;
                        }
                        frame = rich;
                        // Multi-sample HD reports are a short timeline. Replaying the last
                        // packet for the rest of the lease would turn one tap into a buzz.
                        if (frame.Left.SampleCount > 1 || frame.Right.SampleCount > 1 || nintendo is { Empty: false })
                            rich = default;
                        silentWait = Stopwatch.GetElapsedTime(sampledAt, richUntil);
                    }
                    else if (enabled && inputAvailable && desired.IsSilent && sampledAt < clickUntil)
                        frame = new(new(0, .22), new(0, .22));
                    else frame = enabled && inputAvailable ? desired : default;
                    gain = strength;
                    dirty = false;
                }
                bool active = !frame.IsSilent && gain > 0;
                if (forceStop || active || lastActive) {
                    long started = Stopwatch.GetTimestamp();
                    await WriteAsync(HapticProtocol.EncodeBluetooth(frame, sequence++, gain), active ? "写入震动" : "停止震动", 1000);
                    lastSent = Stopwatch.GetTimestamp(); lastActive = active;
                    clock?.Schedule(started, lastPacket ? Math.Max(frame.Left.SampleCount, frame.Right.SampleCount) : 0);
                    lock (gate) {
                        if (lastPacket) nintendo!.Written++;
                        writes++; maxWriteMilliseconds = Math.Max(maxWriteMilliseconds, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        message = test.HasValue ? "正在测试震动" : enabled ? "游戏震动已就绪" : "震动已关闭";
                    }
                }
                if (finish) return;
                // A stop can precede a newer effect. Always re-evaluate after that barrier
                // or an active frame. Quiet test gaps and silent leases sleep until needed.
                if (forceStop || lastActive) continue;
                if (silentWait is { } delay) {
                    var remaining = delay - Stopwatch.GetElapsedTime(sampledAt);
                    if (remaining > TimeSpan.Zero) await signal.WaitAsync((int)Math.Ceiling(remaining.TotalMilliseconds));
                } else await signal.WaitAsync();
            }
        } catch (Exception error) {
            lock (gate) {
                faulted = true; ClearNoLock(); message = "震动暂不可用，按键连接继续工作：" +
                    (FailedStage is { } stage ? stage + "未确认，已停止后续写入。" : error.Message);
            }
            // Never race a compensating stop against an unconfirmed native write.
            if (writeLane.IsUsable) {
                try { await WriteAsync(HapticProtocol.EncodeBluetooth(default, sequence, 0), "故障后停止震动", 500); }
                catch (Exception) { }
            }
            try { warn?.Invoke(message); } catch (Exception) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate) { stopping = true; ClearNoLock(); }
        Wake();
        await worker;
        // Keep the small semaphore alive: a late unmanaged callback may still call SubmitXbox.
    }
}
