using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NS2Pro.Core;

namespace NS2Pro.App.Services;

// Optional, separately installed backend. No GPL library or executable is linked or bundled.
// Wire facts: hbashton/VIIPER VPCM V5, dualsensecombinedaudioduplexv5 (33-byte input).
public sealed class ViiperGamepad : IGameOutput
{
    private readonly object gate = new();
    private readonly int port, bus;
    private readonly TcpClient connection;
    private readonly Stream channel;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Task reader, writer;
    private readonly DualSenseInputBuffer inputs = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly int refreshMilliseconds;
    private TaskCompletionSource? shutdown;
    private long rumbleCommands, rumbleStops, nativeBlocks, nativeActiveBlocks;
    private volatile Exception? failure;
    private int disposed;
    public bool FeedbackAvailable => disposed == 0 && failure is null;
    public event Action<byte, byte>? RumbleChanged;
    public event Action<HapticFrame>? NativeHaptics;
    public event Action<long>? InputForwarded;
    public string FeedbackSummary {
        get { lock (gate) return $"本次增强反馈：普通指令 {Interlocked.Read(ref rumbleCommands)} 次 · 停止 {Interlocked.Read(ref rumbleStops)} 次 · 原生采样 {Interlocked.Read(ref nativeBlocks)} 块 · 非零 {Interlocked.Read(ref nativeActiveBlocks)} 块 · 过期或超限的按键变化 {inputs.Discarded} 次"; }
    }

    internal ViiperGamepad(int port, int bus, TcpClient connection, Stream channel, int refreshMilliseconds = 8)
    {
        this.port = port; this.bus = bus; this.connection = connection; this.channel = channel;
        this.refreshMilliseconds = refreshMilliseconds;
        reader = Task.Run(ReadAsync); writer = Task.Run(WriteAsync);
    }

    public static async Task<string> ProbeAsync(int port = 3242, CancellationToken token = default)
    {
        using var result = await CommandAsync(port, "ping", token);
        if (!result.RootElement.TryGetProperty("server", out var server) || server.GetString() != "VIIPER")
            throw new IOException("本地端口不是 VIIPER 后端");
        return "VIIPER " + (result.RootElement.TryGetProperty("version", out var version) ? version.GetString() : "版本未知");
    }

    public static async Task<ViiperGamepad> CreateAsync(int port, CancellationToken token, Action? onAttached = null)
    {
        await ProbeAsync(port, token);
        int bus = 0;
        TcpClient? stream = null;
        Stream? channel = null;
        try {
            using (var created = await CommandAsync(port, "bus/create", token)) bus = created.RootElement.GetProperty("busId").GetInt32();
            if (bus <= 0) throw new IOException("触觉后端返回无效的设备总线");
            using var device = await CommandAsync(port, $"bus/{bus}/add {{\"type\":\"{DualSenseWire.DeviceType}\"}}", token);
            // Windows can select the new audio endpoint while the stream handshake is in flight.
            onAttached?.Invoke();
            string? id = device.RootElement.GetProperty("devId").GetString();
            if (string.IsNullOrEmpty(id) || !id.All(char.IsAsciiDigit)) throw new IOException("触觉后端返回无效的设备编号");
            stream = new TcpClient { NoDelay = true };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await stream.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            channel = await BackendAccess.OpenAsync(stream, port, timeout.Token);
            await channel.WriteAsync(Encoding.UTF8.GetBytes($"bus/{bus}/{id}\0"), timeout.Token);
            return new(port, bus, stream, channel);
        } catch {
            channel?.Dispose();
            stream?.Dispose();
            if (bus > 0) { try { using var removed = await CommandAsync(port, $"bus/remove {bus}", CancellationToken.None); } catch (Exception) { } }
            throw;
        }
    }

    public void Update(XboxReport report, long receivedAt = 0) => UpdateFrame(report, null, receivedAt);

    public void UpdateFrame(XboxReport report, MotionState? sample, long receivedAt)
    {
        if (failure is not null) throw new IOException("实验性触觉后端已断开，请断开后重试或切回 Xbox 兼容模式", failure);
        lock (gate) {
            if (disposed != 0) return;
            long now = Stopwatch.GetTimestamp();
            bool changed = inputs.Update(report, receivedAt, now);
            if (sample is not null) changed |= inputs.UpdateMotion(sample, now);
            if (changed) WakeWriter();
        }
    }

    public void UpdateMotion(MotionState? state)
    {
        lock (gate) {
            if (disposed == 0 && inputs.UpdateMotion(state, Stopwatch.GetTimestamp())) WakeWriter();
        }
    }

    public void Reset()
    {
        lock (gate) { inputs.Reset(); WakeWriter(); }
        if (failure is not null) throw new IOException("清除输入时增强后端已断开", failure);
    }

    // Release calls are serialized by gate. One signal suffices for the whole queue.
    private void WakeWriter() { if (wake.CurrentCount == 0) wake.Release(); }

    private async Task WriteAsync()
    {
        uint sequence = 0;
        long forwardedGeneration = -1;
        try {
            while (!cancellation.IsCancellationRequested) {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                DualSenseInputBuffer.Frame frame;
                TaskCompletionSource? stopping;
                ValueTask writing;
                lock (gate) {
                    // Reset and native write admission are ordered. Never hold the lock
                    // while waiting for a slow socket to finish.
                    stopping = shutdown;
                    wake.Wait(0);
                    frame = inputs.Take(Stopwatch.GetTimestamp());
                    var packet = DualSenseWire.Encode(1, sequence++, DualSenseWire.Input(frame.Report, frame.Motion));
                    writing = channel.WriteAsync(packet, timeout.Token);
                }
                await writing;
                if (stopping is not null) { stopping.TrySetResult(); return; }
                if (frame.Generation != forwardedGeneration && frame.ReceivedAt > 0) InputForwarded?.Invoke(frame.ReceivedAt);
                forwardedGeneration = frame.Generation;
                // Changed input wakes immediately. The timer drains buffered taps,
                // refreshes unchanged controls and expires motion during a gap.
                await wake.WaitAsync(refreshMilliseconds, cancellation.Token);
            }
        } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) { Fail(error); }
    }

    private async Task ReadAsync()
    {
        uint? previous = null;
        var processor = new DualSenseHaptics();
        long lastMedia = 0;
        bool hadAudio = false;
        try {
            var stream = channel;
            while (!cancellation.IsCancellationRequested) {
                byte[] header = new byte[DualSenseWire.HeaderSize];
                await stream.ReadExactlyAsync(header, cancellation.Token);
                byte[] payload = new byte[DualSenseWire.PayloadLength(header)];
                await stream.ReadExactlyAsync(payload, cancellation.Token);
                byte type = DualSenseWire.Validate(header, payload, ref previous);
                // Recent V5 backends publish the same rear sample in a realtime lane and in
                // the atomic speaker generation. Consume only 0x83, never stretch it by replaying 0x84.
                if (type == 0x84 && payload.Length == DualSenseWire.FeedbackSize) continue;
                int offset;
                if (type == 0x81 && payload.Length == DualSenseWire.FeedbackSize) offset = 0;
                else if (type == 0x83 && payload.Length == 2 + DualSenseWire.FeedbackSize + 1920 &&
                    BinaryPrimitives.ReadUInt16LittleEndian(payload) == DualSenseWire.FeedbackSize) offset = 2;
                else if (type == 0x85 && payload.Length == 9) continue;
                else throw new InvalidDataException("触觉后端的反馈格式不兼容；需要提供 VPCM V5 的 VIIPER 版本");
                if (type == 0x81) {
                    // V5 compact motors are cumulative caches, even after the game restores
                    // audio haptics. Only exact USB output commands carry current enables.
                    // Media snapshots must not renew a stopped compatible-rumble effect.
                    var command = payload.AsSpan(28, 48);
                    if (command[0] == 0x02 && payload[76] != 0x36) {
                        bool compatible = (command[1] & 0x01) != 0 || (command[39] & 0x04) != 0;
                        Interlocked.Increment(ref rumbleCommands);
                        if (!compatible || (command[3] == 0 && command[4] == 0)) Interlocked.Increment(ref rumbleStops);
                        RumbleChanged?.Invoke(compatible ? command[4] : (byte)0, compatible ? command[3] : (byte)0);
                    }
                    continue;
                }
                int carrier = offset + 76;
                if (payload[carrier] != 0x36 || payload[carrier + 76] != 0x92 || payload[carrier + 77] != 64)
                    throw new InvalidDataException("触觉后端没有有效的原生触觉采样");
                if (lastMedia != 0 && Stopwatch.GetElapsedTime(lastMedia).TotalMilliseconds > 100) { processor.Reset(); hadAudio = false; }
                lastMedia = Stopwatch.GetTimestamp();
                var frame = processor.Process(payload.AsSpan(carrier + 78, 64));
                Interlocked.Increment(ref nativeBlocks);
                if (!frame.IsSilent) Interlocked.Increment(ref nativeActiveBlocks);
                if (!frame.IsSilent || hadAudio) NativeHaptics?.Invoke(frame);
                hadAudio = !frame.IsSilent;
            }
        } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) { Fail(error); }
    }

    private void Fail(Exception error)
    {
        if (cancellation.IsCancellationRequested) return;
        failure = error;
        try { NativeHaptics?.Invoke(default); RumbleChanged?.Invoke(0, 0); } catch (Exception) { }
        cancellation.Cancel(); connection.Dispose();
    }

    private static async Task<JsonDocument> CommandAsync(int port, string command, CancellationToken token)
    {
        if (port is < 1024 or > 65535) throw new ArgumentException("本地后端端口无效");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(4));
        using var client = new TcpClient { NoDelay = true };
        try {
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token).ConfigureAwait(false);
            using var stream = await BackendAccess.OpenAsync(client, port, timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(command + "\0"), timeout.Token).ConfigureAwait(false);
            using var body = new MemoryStream();
            byte[] buffer = new byte[2048];
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0) {
                if (body.Length + read > 65536) throw new IOException("触觉后端响应过大");
                body.Write(buffer, 0, read);
            }
            var json = JsonDocument.Parse(body.ToArray());
            if (json.RootElement.TryGetProperty("status", out _)) {
                json.Dispose(); throw new IOException("触觉后端拒绝请求，请检查版本、localhost 访问及 USBIP 驱动");
            }
            return json;
        } catch (SocketException error) {
            throw new IOException("未找到本地 VIIPER。请先启动兼容的 V5 后端，或改回 Xbox 兼容模式。", error);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        if (!writer.IsCompleted && !cancellation.IsCancellationRequested) {
            lock (gate) {
                shutdown = new(TaskCreationOptions.RunContinuationsAsynchronously);
                inputs.Reset(); WakeWriter();
            }
            // Best effort before bus removal. A blocked backend cannot delay shutdown indefinitely.
            shutdown.Task.Wait(TimeSpan.FromMilliseconds(100));
        }
        cancellation.Cancel(); connection.Dispose();
        try { Task.WhenAll(reader, writer).Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        channel.Dispose();
        try { using var removed = CommandAsync(port, $"bus/remove {bus}", CancellationToken.None).GetAwaiter().GetResult(); } catch (Exception) { }
        GC.KeepAlive(this);
    }
}

/// <summary>Accessed under the output lock. Preserve short digital transitions without
/// replaying a stale trajectory when the backend stalls.</summary>
internal sealed class DualSenseInputBuffer
{
    internal const int Capacity = 16;
    internal const int MaxAgeMilliseconds = 125;
    internal readonly record struct Frame(XboxReport Report, MotionState? Motion, long ReceivedAt, long Generation);
    private readonly Queue<(Frame State, long QueuedAt)> pending = new(Capacity);
    private Frame latest;
    private bool resetPending;
    private MotionState? motion;
    internal bool HasPending => resetPending || pending.Count != 0;
    internal long Discarded { get; private set; }
    internal bool Update(XboxReport report, long receivedAt, long now)
    {
        var previous = latest.Report;
        latest = new(report, null, receivedAt, latest.Generation + 1);
        if (previous.Buttons == report.Buttons && previous.LeftTrigger == report.LeftTrigger &&
            previous.RightTrigger == report.RightTrigger) {
            // A queued edge already carries the newest axes. Do not accelerate
            // playback of buffered taps with a stream of analog updates.
            return !HasPending && (previous.LeftX != report.LeftX || previous.LeftY != report.LeftY ||
                previous.RightX != report.RightX || previous.RightY != report.RightY);
        }
        if (pending.Count == Capacity) { pending.Dequeue(); Discarded++; }
        pending.Enqueue((latest, now));
        return true;
    }

    internal bool UpdateMotion(MotionState? state, long now)
    {
        var previous = motion;
        motion = state;
        if (HasPending) return false;
        // Refresh age even when the sensor values are identical. A new sample
        // after expiry needs a wake to resume a previously zeroed angular rate.
        return previous?.Gyroscope != state?.Gyroscope || previous?.Acceleration != state?.Acceleration ||
            MotionProtocol.IsFresh(previous, now) != MotionProtocol.IsFresh(state, now);
    }

    internal void Reset()
    {
        pending.Clear(); motion = null;
        latest = new(default, null, 0, latest.Generation + 1);
        resetPending = true;
    }

    internal Frame Take(long now)
    {
        if (resetPending) { resetPending = false; return default; }
        while (pending.TryPeek(out var first) &&
            Stopwatch.GetElapsedTime(first.QueuedAt, now).TotalMilliseconds > MaxAgeMilliseconds)
            { pending.Dequeue(); Discarded++; }
        var frame = pending.TryDequeue(out var next) ? next.State : latest;
        var report = latest.Report;
        report.Buttons = frame.Report.Buttons;
        report.LeftTrigger = frame.Report.LeftTrigger;
        report.RightTrigger = frame.Report.RightTrigger;
        var sample = motion;
        if (sample is not null && !MotionProtocol.IsFresh(sample, now))
            sample = sample with { Gyroscope = default };
        return frame with { Report = report, Motion = sample };
    }
}
