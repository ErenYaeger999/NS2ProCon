using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NS2Pro.Core;

namespace NS2Pro.App.Services;

// Optional, separately installed backend. No GPL library or executable is linked or bundled.
// DualSense uses VPCM V5. Nintendo uses the fixed-size ns2pro stream.
public sealed class ViiperGamepad : IGameOutput
{
    private readonly object gate = new();
    private readonly int port, bus;
    private readonly TcpClient connection;
    private readonly Stream channel;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Task reader, writer;
    private readonly ViiperInputBuffer inputs = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly int refreshMilliseconds;
    private readonly bool nintendo;
    private TaskCompletionSource? shutdown;
    private long rumbleCommands, rumbleStops, nativeBlocks, nativeActiveBlocks;
    private volatile Exception? failure;
    private int disposed;
    public bool FeedbackAvailable => disposed == 0 && failure is null;
    public event Action<byte, byte>? RumbleChanged;
    public event Action<HapticFrame>? NativeHaptics;
    public event Action<long>? InputForwarded;
    public string FeedbackSummary {
        get { lock (gate) return nintendo ?
            $"Nintendo HD 震动 · 指令 {Interlocked.Read(ref rumbleCommands)} 次 · 停止 {Interlocked.Read(ref rumbleStops)} 次 · 过期或超限的按键变化 {inputs.Discarded} 次" :
            $"PlayStation 触觉 · 普通指令 {Interlocked.Read(ref rumbleCommands)} 次 · 停止 {Interlocked.Read(ref rumbleStops)} 次 · 原生采样 {Interlocked.Read(ref nativeBlocks)} 块 · 非零 {Interlocked.Read(ref nativeActiveBlocks)} 块 · 过期或超限的按键变化 {inputs.Discarded} 次"; }
    }

    internal ViiperGamepad(int port, int bus, TcpClient connection, Stream channel, int refreshMilliseconds = 8, bool nintendo = false)
    {
        this.port = port; this.bus = bus; this.connection = connection; this.channel = channel;
        this.refreshMilliseconds = refreshMilliseconds;
        this.nintendo = nintendo;
        reader = Task.Run(ReadAsync); writer = Task.Run(WriteAsync);
    }

    public static async Task<string> ProbeAsync(int port = 3242, CancellationToken token = default)
    {
        using var result = await CommandAsync(port, "ping", token);
        if (!result.RootElement.TryGetProperty("server", out var server) || server.GetString() != "VIIPER")
            throw new IOException("本地端口不是 VIIPER 后端");
        return "VIIPER " + (result.RootElement.TryGetProperty("version", out var version) ? version.GetString() : "版本未知");
    }

    public static async Task<ViiperGamepad> CreateAsync(int port, CancellationToken token, Action? onAttached = null, bool nintendo = false)
    {
        await ProbeAsync(port, token);
        int bus = 0;
        TcpClient? stream = null;
        Stream? channel = null;
        try {
            using (var created = await CommandAsync(port, "bus/create", token)) bus = created.RootElement.GetProperty("busId").GetInt32();
            if (bus <= 0) throw new IOException("VIIPER 后端返回无效的设备总线");
            string type = nintendo ? SwitchProWire.DeviceType : DualSenseWire.DeviceType;
            using var device = await CommandAsync(port, $"bus/{bus}/add {{\"type\":\"{type}\"}}", token);
            // Windows can select the new audio endpoint while the stream handshake is in flight.
            onAttached?.Invoke();
            string? id = device.RootElement.GetProperty("devId").GetString();
            if (string.IsNullOrEmpty(id) || !id.All(char.IsAsciiDigit)) throw new IOException("VIIPER 后端返回无效的设备编号");
            stream = new TcpClient { NoDelay = true };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await stream.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            channel = await BackendAccess.OpenAsync(stream, port, timeout.Token);
            await channel.WriteAsync(Encoding.UTF8.GetBytes($"bus/{bus}/{id}\0"), timeout.Token);
            return new(port, bus, stream, channel, nintendo: nintendo);
        } catch {
            channel?.Dispose();
            stream?.Dispose();
            if (bus > 0) { try { using var removed = await CommandAsync(port, $"bus/remove {bus}", CancellationToken.None); } catch (Exception) { } }
            throw;
        }
    }

    public void Update(XboxReport report, long receivedAt = 0) => UpdateFrame(report, null, receivedAt);

    public void UpdateInput(ControllerInput input, MotionState? sample, long receivedAt) =>
        QueueFrame(input.Xbox, sample, receivedAt, nintendo ? input.NintendoButtons : 0,
            nintendo ? TouchpadAction.None : input.Touchpad);

    public void UpdateFrame(XboxReport report, MotionState? sample, long receivedAt) =>
        QueueFrame(report, sample, receivedAt, 0);

    private void QueueFrame(XboxReport report, MotionState? sample, long receivedAt, uint nativeButtons,
        TouchpadAction touchpad = TouchpadAction.None)
    {
        if (failure is not null) throw new IOException("VIIPER 后端已断开，请断开后重试或切回 Xbox 兼容模式", failure);
        lock (gate) {
            if (disposed != 0) return;
            long now = Stopwatch.GetTimestamp();
            bool changed = inputs.Update(report, receivedAt, now, nativeButtons, touchpad);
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
                ViiperInputBuffer.Frame frame;
                TaskCompletionSource? stopping;
                ValueTask writing;
                lock (gate) {
                    // Reset and native write admission are ordered. Never hold the lock
                    // while waiting for a slow socket to finish.
                    stopping = shutdown;
                    wake.Wait(0);
                    frame = inputs.Take(Stopwatch.GetTimestamp());
                    var packet = nintendo ? SwitchProWire.Input(frame.NativeButtons, frame.Report, frame.Motion) :
                        DualSenseWire.Encode(1, sequence++, DualSenseWire.Input(frame.Report, frame.Motion, frame.Touch));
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

    private async Task ReadNintendoAsync()
    {
        var buffer = new byte[SwitchProWire.FeedbackSize];
        while (!cancellation.IsCancellationRequested) {
            await channel.ReadExactlyAsync(buffer, cancellation.Token);
            if (SwitchProWire.Feedback(buffer) is not { } frame) continue;
            Interlocked.Increment(ref rumbleCommands);
            if (frame.IsSilent) Interlocked.Increment(ref rumbleStops);
            NativeHaptics?.Invoke(frame);
        }
    }

    private async Task ReadAsync()
    {
        uint? previous = null;
        long lastMedia = 0;
        bool hadAudio = false;
        try {
            if (nintendo) { await ReadNintendoAsync(); return; }
            var processor = new DualSenseHaptics();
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
                else throw new InvalidDataException("VIIPER 后端的反馈格式不兼容；需要提供 VPCM V5 的 VIIPER 版本");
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
                    throw new InvalidDataException("VIIPER 后端没有有效的原生触觉采样");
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
                if (body.Length + read > 65536) throw new IOException("VIIPER 后端响应过大");
                body.Write(buffer, 0, read);
            }
            var json = JsonDocument.Parse(body.ToArray());
            if (json.RootElement.TryGetProperty("status", out _)) {
                json.Dispose(); throw new IOException("VIIPER 后端拒绝请求，请检查版本、localhost 访问及 USBIP 驱动");
            }
            return json;
        } catch (SocketException error) {
            throw new IOException("未找到本地 VIIPER。请先启动兼容的后端，或改回 Xbox 兼容模式。", error);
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
internal sealed class ViiperInputBuffer
{
    internal const int Capacity = 16;
    internal const int MaxAgeMilliseconds = 125;
    internal readonly record struct Frame(XboxReport Report, MotionState? Motion, long ReceivedAt, long Generation,
        uint NativeButtons = 0, DualSenseTouch Touch = default);
    private readonly Queue<(Frame State, long QueuedAt, TouchpadAction Action)> pending = new(Capacity);
    private readonly DualSenseTouchpad pad = new();
    private TouchpadAction latestAction;
    private TouchpadAction HeldAction => latestAction == TouchpadAction.Click ? latestAction : TouchpadAction.None;
    private Frame latest;
    private bool resetPending;
    private MotionState? motion;
    internal bool HasPending => resetPending || pending.Count != 0;
    internal long Discarded { get; private set; }
    internal bool Update(XboxReport report, long receivedAt, long now, uint nativeButtons = 0,
        TouchpadAction touchpad = TouchpadAction.None)
    {
        var previous = latest.Report;
        bool sameNative = latest.NativeButtons == nativeButtons;
        latest = new(report, null, receivedAt, latest.Generation + 1, nativeButtons);
        bool sameAction = latestAction == touchpad;
        latestAction = touchpad;
        if (sameNative && sameAction && previous.Buttons == report.Buttons && previous.LeftTrigger == report.LeftTrigger &&
            previous.RightTrigger == report.RightTrigger) {
            // A queued edge already carries the newest axes. Do not accelerate
            // playback of buffered taps with a stream of analog updates.
            return !HasPending && (previous.LeftX != report.LeftX || previous.LeftY != report.LeftY ||
                previous.RightX != report.RightX || previous.RightY != report.RightY);
        }
        if (pending.Count == Capacity) { pending.Dequeue(); Discarded++; }
        // A click follows the physical button. A swipe is only queued on its leading edge.
        pending.Enqueue((latest, now, sameAction ? HeldAction : touchpad));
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
        latestAction = TouchpadAction.None;
        pad.Reset();
        latest = new(default, null, 0, latest.Generation + 1);
        resetPending = true;
    }

    internal Frame Take(long now)
    {
        if (resetPending) { resetPending = false; return default; }
        while (pending.TryPeek(out var first) &&
            Stopwatch.GetElapsedTime(first.QueuedAt, now).TotalMilliseconds > MaxAgeMilliseconds)
            { pending.Dequeue(); Discarded++; }
        bool queued = pending.TryDequeue(out var next);
        var frame = queued ? next.State : latest;
        var touch = pad.Sample(queued ? next.Action : HeldAction, now);
        var report = latest.Report;
        report.Buttons = frame.Report.Buttons;
        report.LeftTrigger = frame.Report.LeftTrigger;
        report.RightTrigger = frame.Report.RightTrigger;
        var sample = motion;
        if (sample is not null && !MotionProtocol.IsFresh(sample, now))
            sample = sample with { Gyroscope = default };
        return frame with { Report = report, Motion = sample, Touch = touch };
    }
}

/// <summary>Sample a single finger on the writer clock, independently of Bluetooth report rate.</summary>
internal sealed class DualSenseTouchpad
{
    private const int SwipeMilliseconds = 144;
    private const int CenterX = 960, CenterY = 540; // 1920 x 1080, origin at top left
    private DualSenseTouch finger;
    private TouchpadAction swipe, deferred;
    private long started;

    internal void Reset()
    {
        finger = default;
        swipe = deferred = TouchpadAction.None;
    }

    internal DualSenseTouch Sample(TouchpadAction action, long now)
    {
        if (action == TouchpadAction.None && deferred != TouchpadAction.None &&
            Stopwatch.GetElapsedTime(started, now).TotalMilliseconds <= ViiperInputBuffer.MaxAgeMilliseconds)
            action = deferred;
        deferred = TouchpadAction.None;
        if (action == TouchpadAction.Click && finger.Clicked) return finger;
        if (action != TouchpadAction.None) {
            if (finger.Active) {
                // Separate consecutive gestures even for games that ignore tracking IDs.
                deferred = action;
                started = now;
                return Lift();
            }
            byte id = (byte)((finger.TrackingId + 1) & 0x7f);
            finger = new(CenterX, CenterY, id, true, action == TouchpadAction.Click);
            if (finger.Clicked) return finger;
            swipe = action;
            started = now;
        }
        if (swipe == TouchpadAction.None) return finger.Active ? Lift() : finger;
        double elapsed = Stopwatch.GetElapsedTime(started, now).TotalMilliseconds;
        if (elapsed > SwipeMilliseconds + 40) return Lift(); // writer stalled past the end
        double t = Math.Clamp(elapsed / SwipeMilliseconds, 0, 1);
        double offset = 0.7 * (2 * t * t * (3 - 2 * t) - 1); // smooth 15% to 85% of the pad
        var (dx, dy) = swipe switch {
            TouchpadAction.SwipeLeft => (-1, 0), TouchpadAction.SwipeRight => (1, 0),
            TouchpadAction.SwipeUp => (0, -1), TouchpadAction.SwipeDown => (0, 1),
            _ => (0, 0)
        };
        if (t == 1) swipe = TouchpadAction.None; // send the endpoint once, then lift
        return finger = finger with {
            X = (ushort)Math.Round(CenterX * (1 + dx * offset)),
            Y = (ushort)Math.Round(CenterY * (1 + dy * offset))
        };
    }

    private DualSenseTouch Lift()
    {
        swipe = TouchpadAction.None;
        return finger = finger with { Active = false, Clicked = false };
    }
}
