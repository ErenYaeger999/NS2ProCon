using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NS2Pro.Core;

/// <summary>Only accessed under the owning session's lock. Each packet already
/// contains a short, ordered stereo waveform. Never replay a multi-sample packet.</summary>
internal sealed class NintendoHapticStream
{
    private const int Capacity = 3;
    private static readonly long MaxAge = Stopwatch.Frequency * 35 / 1000;
    private readonly Queue<(HapticFrame Frame, long Time)> packets = new(Capacity);

    internal long Written { get; set; }
    internal long Dropped { get; private set; }
    internal long Cancelled { get; private set; }
    internal bool Empty => packets.Count == 0;

    internal void Enqueue(HapticFrame frame, long now)
    {
        if (packets.Count == Capacity) {
            if (!packets.Dequeue().Frame.IsSilent) Dropped++;
        }
        packets.Enqueue((frame, now));
    }

    internal void DiscardStale(long now)
    {
        while (packets.TryPeek(out var pending) && now - pending.Time > MaxAge) {
            if (!packets.Dequeue().Frame.IsSilent) Dropped++;
        }
    }

    internal HapticFrame Take() => packets.Dequeue().Frame;

    internal void Clear()
    {
        while (packets.TryDequeue(out var pending))
            if (!pending.Frame.IsSilent) Cancelled++;
    }
}

/// <summary>Per-connection timer. Do not change the process/system timer resolution
/// or spin on an input thread. Only one wait can be outstanding, on the BLE writer.</summary>
internal sealed class NintendoHapticClock : WaitHandle
{
    private long next, earliest;
    private const uint HighResolution = 2, ModifyAndSynchronize = 0x100002;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period,
        nint completion, nint state, bool resume);

    internal NintendoHapticClock()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134))
            SafeWaitHandle = CreateWaitableTimerExW(0, 0, HighResolution, ModifyAndSynchronize);
    }

    internal void Schedule(long started, int samples)
    {
        // SDL sends conventional one-sample states at ~12 ms. HD packets
        // contain two or three 5 ms samples. Charge the write to this period
        // and absorb small timer jitter, but never flush a backlog in a burst.
        int milliseconds = samples switch { 1 => 12, 2 => 10, _ => 15 };
        long interval = Stopwatch.Frequency * milliseconds / 1000;
        if (next == 0 || started - next >= interval) next = started;
        next += interval;
        earliest = started + interval - Stopwatch.Frequency * 2 / 1000;
    }

    internal Task WaitAsync()
    {
        if (next == 0) return Task.CompletedTask;
        long due = Stopwatch.GetElapsedTime(Math.Max(next, earliest), Stopwatch.GetTimestamp()).Ticks;
        if (due >= 0) return Task.CompletedTask;
        // Negative FILETIME values are relative 100 ns intervals.
        if (SafeWaitHandle.IsInvalid || !SetWaitableTimer(SafeWaitHandle, ref due, 0, 0, 0, false))
            return Task.Delay((int)Math.Ceiling(-due / (double)TimeSpan.TicksPerMillisecond));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ThreadPool.RegisterWaitForSingleObject(this, static (state, _) => ((TaskCompletionSource)state!).TrySetResult(),
            ready, 100, executeOnlyOnce: true);
        return ready.Task;
    }
}
