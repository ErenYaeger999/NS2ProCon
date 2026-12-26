using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Diagnostics;
using NS2Pro.App.Services;
using NS2Pro.Core;

internal static class NativeHapticChecks
{
    public static async Task<int> RunAsync()
    {
        int passed = 0;
        void Check(bool value, string description) { if (!value) throw new Exception("Native haptics: " + description); passed++; }
        static bool Reject(Action action) { try { action(); return false; } catch (InvalidDataException) { return true; } }
        var encoded = DualSenseWire.Input(new XboxReport { Buttons = 0x1000 | 0x200 | 1, LeftX = 32767, LeftY = 32767, LeftTrigger = 255 });
        Check(encoded.Length == 33 && encoded[0] == 127 && encoded[1] == 129, "signed sticks and vertical orientation");
        Check(BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(4)) == (0x20 | 0x200 | 0x400) && encoded[8] == 1 && encoded[9] == 255, "Cross, R1, L2 and dpad use the selected XInput mapping");
        var packet = DualSenseWire.Encode(0x81, uint.MaxValue, new byte[474]);
        uint? previous = null;
        Check(DualSenseWire.Validate(packet.AsSpan(0, 16), packet.AsSpan(16), ref previous) == 0x81, "valid V5 frame");
        var wrapped = DualSenseWire.Encode(0x81, 0, new byte[474]);
        Check(DualSenseWire.Validate(wrapped.AsSpan(0, 16), wrapped.AsSpan(16), ref previous) == 0x81, "wire sequence wraps");
        wrapped[^1] ^= 1;
        Check(Reject(() => { uint? p = null; DualSenseWire.Validate(wrapped.AsSpan(0, 16), wrapped.AsSpan(16), ref p); }), "corrupt payload fails closed");
        packet[4] = 4;
        Check(Reject(() => DualSenseWire.PayloadLength(packet.AsSpan(0, 16))), "older wire versions cannot be silently misparsed");
        packet[4] = 5; packet[6] = 255; packet[7] = 255;
        Check(Reject(() => DualSenseWire.PayloadLength(packet.AsSpan(0, 16))), "unbounded frame allocation is rejected");
        var gap = DualSenseWire.Encode(0x81, 5, new byte[474]);
        Check(Reject(() => { uint? p = 1; DualSenseWire.Validate(gap.AsSpan(0, 16), gap.AsSpan(16), ref p); }), "feedback sequence gaps are explicit");

        var processor = new DualSenseHaptics();
        var tone = new byte[128];
        for (int i = 0; i < 64; i++) {
            tone[2 * i] = unchecked((byte)(sbyte)(60 * Math.Sin(2 * Math.PI * 160 * i / 3000)));
            tone[2 * i + 1] = unchecked((byte)(sbyte)(60 * Math.Sin(2 * Math.PI * 400 * i / 3000)));
        }
        processor.Process(tone.AsSpan(0, 64));
        var frame = processor.Process(tone.AsSpan(64, 64));
        Check(frame.Left.LowFrequency is >= 381 and <= 387 && frame.Right.HighFrequency is >= 508 and <= 511 &&
              frame.Left.SampleCount == 2 && frame.Right.SampleCount == 2,
            "160 and 400 Hz retain independent pitch with bounded Nintendo wire codes and multiple time slots");
        Check(frame.Left.LowAmplitude > .3 && frame.Right.HighAmplitude > .3 && frame.Left.HighAmplitude < .1 && frame.Right.LowAmplitude < .1, "bands stay distinct with bounded gain");
        processor.Reset();
        Check(processor.Process(new byte[64]).IsSilent, "new audio epochs contain no stale samples");
        processor.Process(Enumerable.Repeat((byte)127, 64).ToArray());
        Check(processor.Process(Enumerable.Repeat((byte)127, 64).ToArray()).IsSilent, "DC bias is not converted to vibration");
        Check(Reject(() => processor.Process(new byte[63])), "partial audio samples are rejected");
        var invalid = AppSettings.FromJson("{\"OutputMode\":99,\"ViiperPort\":1}");
        Check(invalid.RequestedOutput == GameOutputMode.Xbox && invalid.ViiperPort == 1024, "malformed settings cannot enable the experimental output");

        var a = new XboxReport { Buttons = 0x1000 };
        var b = new XboxReport { Buttons = 0x2000 };
        var buffered = new ViiperInputBuffer();
        long tick = Stopwatch.Frequency;
        buffered.Update(a, 1, tick);
        buffered.Update(default, 2, tick);
        Check(buffered.Take(tick + Stopwatch.Frequency).Report.Buttons == 0 && !buffered.HasPending && buffered.Discarded == 2,
            "a stalled backend never replays expired taps");
        for (int i = 0; i < 50; i++) buffered.Update(i % 2 == 0 ? a : b, i + 1, tick);
        int retained = 0;
        while (buffered.HasPending) { buffered.Take(tick); retained++; }
        Check(retained == ViiperInputBuffer.Capacity && buffered.Take(tick).Report.Buttons == b.Buttons &&
            buffered.Discarded == 2 + 50 - retained,
            "overflow retains only a bounded recent history and settles on the live state");
        buffered.Update(a, 51, tick);
        buffered.Update(new() { Buttons = a.Buttons, LeftY = 999 }, 52, tick);
        Check(buffered.Take(tick).Report.LeftY == 999 && !buffered.HasPending, "held keys coalesce and use the latest axes");

        var burst = new ViiperInputBuffer();
        XboxReport[] chord = [a, default, a, new() { Buttons = 0x1001, LeftTrigger = 255 },
            new() { Buttons = 0x1001, RightTrigger = 255 }, default];
        foreach (var state in chord) burst.Update(state, tick, tick);
        Check(chord.All(expected => burst.Take(tick + Stopwatch.Frequency / 50).Report.Equals(expected)) && !burst.HasPending,
            "a 20 ms backlog preserves a double tap, D-pad chord and both digital trigger transitions");

        await CheckLowLatencyAsync(Check);

        foreach (bool reset in new[] { false, true }) {
            using var stream = new HeldStream();
            // No socket is connected. Port zero rejects cleanup commands before any connect.
            using (var pad = new ViiperGamepad(0, 0, new TcpClient(), stream)) {
                await stream.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
                pad.Update(a, 1);
                pad.Update(default, 2);
                if (reset) {
                    pad.UpdateMotion(new(new(10, 0, 0), new(0, 1, 0), Stopwatch.GetTimestamp()));
                    pad.Reset();
                    pad.Update(b, 3);
                }
                stream.Resume.TrySetResult();
                await HapticChecks.Until(() => stream.Packets.Count >= 3);
                var packets = stream.Packets.ToArray();
                if (reset) {
                    Check(packets[1] == (0, 0, 0) && packets[2] == (0x40, 0, 0),
                        "reset clears queued taps and gyro and forces neutral before newer input");
                } else {
                    Check(packets[1] == (0x20, 0, 0) && packets[2] == (0, 0, 0),
                        "the actual wire writer transmits both edges of a tap during a blocked write");
                }
            }
            Check(stream.Packets.Last() == (0, 0, 0), "dispose flushes neutral before removing the virtual bus");
        }

        var requests = new ConcurrentQueue<string>();
        var allowFeedback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dropStream = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkStops = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopsSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var validInput = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expiredMotion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        var handlers = new ConcurrentBag<Task>();
        var server = Task.Run(async () => {
            try {
                while (!stop.IsCancellationRequested) {
                    var client = await listener.AcceptTcpClientAsync(stop.Token);
                    handlers.Add(Handle(client));
                }
            } catch (OperationCanceledException) { }
        });
        async Task Handle(TcpClient client)
        {
            using (client) {
                var stream = client.GetStream();
                var name = new List<byte>();
                var one = new byte[1];
                while (true) {
                    await stream.ReadExactlyAsync(one, stop.Token);
                    if (one[0] == 0) break;
                    if (name.Count > 500) throw new Exception("Bad test request");
                    name.Add(one[0]);
                }
                string command = Encoding.UTF8.GetString(name.ToArray()); requests.Enqueue(command);
                string answer = command switch {
                    "ping" => "{\"server\":\"VIIPER\",\"version\":\"test-v5\"}",
                    "bus/create" => "{\"busId\":47}",
                    "bus/47/remove 1" or "bus/remove 47" => "{}",
                    _ => "{\"busId\":47,\"devId\":\"1\"}"
                };
                if (command != "bus/47/1") { await stream.WriteAsync(Encoding.UTF8.GetBytes(answer), stop.Token); return; }
                uint? last = null;
                while (true) {
                    var head = new byte[16]; await stream.ReadExactlyAsync(head, stop.Token);
                    var body = new byte[DualSenseWire.PayloadLength(head)]; await stream.ReadExactlyAsync(body, stop.Token);
                    DualSenseWire.Validate(head, body, ref last);
                    if (body.Length == 33 && body[0] == 127 && BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4)) == 0x20 &&
                        BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(21)) == 160 && BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(29)) == 8192) {
                        validInput.TrySetResult(); break;
                    }
                }
                while (true) {
                    var head = new byte[16]; await stream.ReadExactlyAsync(head, stop.Token);
                    var body = new byte[DualSenseWire.PayloadLength(head)]; await stream.ReadExactlyAsync(body, stop.Token);
                    DualSenseWire.Validate(head, body, ref last);
                    if (body.AsSpan(21, 6).ToArray().All(x => x == 0) && BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(29)) == 8192 &&
                        BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4)) == 0x20) {
                        expiredMotion.TrySetResult(); break;
                    }
                }
                await allowFeedback.Task.WaitAsync(stop.Token);
                byte[] feedback = new byte[474]; feedback[0] = 57; feedback[1] = 23;
                // Exact USB command at 28; compact motor fields are cached by VIIPER.
                feedback[28] = 0x02; feedback[29] = 0x03; feedback[31] = 57; feedback[32] = 23;
                var first = DualSenseWire.Encode(0x81, 10, feedback);
                await stream.WriteAsync(first.AsMemory(0, 3), stop.Token); // fragmented TCP header
                await stream.WriteAsync(first.AsMemory(3), stop.Token);
                for (int i = 0; i < 2; i++) {
                    var media = new byte[2 + 474 + 1920];
                    BinaryPrimitives.WriteUInt16LittleEndian(media, 474);
                    feedback.CopyTo(media, 2);
                    int carrier = 2 + 76;
                    media[carrier] = 0x36; media[carrier + 76] = 0x92; media[carrier + 77] = 64;
                    tone.AsSpan(i * 64, 64).CopyTo(media.AsSpan(carrier + 78, 64));
                    await stream.WriteAsync(DualSenseWire.Encode(0x84, (uint)(11 + i * 2), media.AsSpan(2, 474)), stop.Token);
                    await stream.WriteAsync(DualSenseWire.Encode(0x83, (uint)(12 + i * 2), media), stop.Token);
                }
                await checkStops.Task.WaitAsync(stop.Token);
                // SDL-style stop restores audio haptics by clearing rumble enables.
                // VIIPER intentionally leaves its compact motor fields at the previous values.
                Array.Clear(feedback, 28, 48); feedback[28] = 0x02;
                await stream.WriteAsync(DualSenseWire.Encode(0x81, 15, feedback), stop.Token);
                var silentMedia = new byte[2 + 474 + 1920];
                BinaryPrimitives.WriteUInt16LittleEndian(silentMedia, 474);
                feedback.CopyTo(silentMedia, 2);
                silentMedia[78] = 0x36; silentMedia[154] = 0x92; silentMedia[155] = 64;
                await stream.WriteAsync(DualSenseWire.Encode(0x83, 16, silentMedia), stop.Token);
                await stream.WriteAsync(DualSenseWire.Encode(0x83, 17, silentMedia), stop.Token);
                // Improved rumble uses a different enable bit and must also remain supported.
                feedback[29] = 0x02; feedback[67] = 0x04; feedback[31] = 88; feedback[32] = 44;
                await stream.WriteAsync(DualSenseWire.Encode(0x81, 18, feedback), stop.Token);
                feedback[31] = 0; feedback[32] = 0;
                await stream.WriteAsync(DualSenseWire.Encode(0x81, 19, feedback), stop.Token);
                // A selector-only report's padding is not a new compatible-rumble command.
                feedback[67] = 0; feedback[31] = 255; feedback[32] = 255;
                await stream.WriteAsync(DualSenseWire.Encode(0x81, 20, feedback), stop.Token);
                // A subsequent LED command must not revive the compact cached motor values.
                Array.Clear(feedback, 28, 48); feedback[28] = 0x02; feedback[30] = 0x04;
                await stream.WriteAsync(DualSenseWire.Encode(0x81, 21, feedback), stop.Token);
                stopsSent.TrySetResult();
                await dropStream.Task.WaitAsync(stop.Token);
            }
        }
        try {
            Check((await ViiperGamepad.ProbeAsync(port)).Contains("test-v5"), "non-mutating backend identity probe");
            var attached = new List<string>();
            using (var output = await ViiperGamepad.CreateAsync(port, CancellationToken.None, () => attached.Add(requests.Last()))) {
                Check(attached.Count == 1 && attached[0].StartsWith("bus/47/add "),
                    "audio protection starts on bus attachment before the feedback stream handshake");
                int richFrames = 0;
                var ordinary = new ConcurrentQueue<(byte Low, byte High)>();
                var forwarded = new ConcurrentQueue<long>();
                var timing = new InputPerformance();
                output.InputForwarded += at => { forwarded.Enqueue(at); timing.RecordForward(at); };
                output.RumbleChanged += (low, high) => ordinary.Enqueue((low, high));
                output.NativeHaptics += _ => Interlocked.Increment(ref richFrames);
                long receivedAt = Stopwatch.GetTimestamp();
                output.Update(new() { Buttons = 0x1000, LeftX = 32767 }, receivedAt);
                output.UpdateMotion(new(new(10, 0, 0), new(0, 1, 0), receivedAt));
                await validInput.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Check(true, "real V5 writer forwards sensor state with the same gamepad and valid frame sequencing");
                await expiredMotion.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Check(true, "writer expires angular velocity independently of further notifications, retaining gravity and buttons");
                await HapticChecks.Until(() => !forwarded.IsEmpty);
                await Task.Delay(40);
                Check(forwarded.ToArray().SequenceEqual(new[] { receivedAt }) && timing.Snapshot.Samples == 1,
                    "real TCP submissions credit one source report, never the faster repeated virtual refreshes");
                long nextReceivedAt = Stopwatch.GetTimestamp();
                output.Update(new() { Buttons = 0x1000, LeftX = 32767 }, nextReceivedAt);
                await HapticChecks.Until(() => forwarded.Count == 2);
                Check(forwarded.Last() == nextReceivedAt && timing.Snapshot.ForwardMedianMilliseconds is >= 0,
                    "unchanged controls in a new physical report still receive completed host-forward timing");
                allowFeedback.TrySetResult();
                await HapticChecks.Until(() => richFrames == 2 && !ordinary.IsEmpty);
                Check(true, "loopback V5 input, fragmented feedback, ordinary fallback and stereo haptics without duplicated realtime samples");
                Check(ordinary.ToArray().SequenceEqual(new (byte, byte)[] { (23, 57) }), "media snapshots do not replay compact cached rumble");
                checkStops.TrySetResult();
                await stopsSent.Task.WaitAsync(TimeSpan.FromSeconds(3));
                await HapticChecks.Until(() => ordinary.Count >= 6);
                Check(ordinary.ToArray().SequenceEqual(new (byte, byte)[] { (23, 57), (0, 0), (44, 88), (0, 0), (0, 0), (0, 0) }),
                    "classic/improved rumble stops, audio selection and LED reports cannot resurrect stale motor strengths");
                dropStream.TrySetResult();
                await HapticChecks.Until(() => !output.FeedbackAvailable);
                bool failed = false;
                try { output.Update(default); } catch (IOException) { failed = true; }
                Check(failed, "backend loss is explicit rather than a silent controller change");
                await Task.Run(() => {
                    SynchronizationContext.SetSynchronizationContext(new NonPumpingContext());
                    output.Dispose();
                }).WaitAsync(TimeSpan.FromSeconds(6));
                Check(true, "cleanup cannot deadlock a UI thread with a non-pumping synchronization context");
            }
            Check(requests.Contains("bus/remove 47") && requests.All(r => !r.Contains("remove 1") && !r.Contains("remove 17")), "cleanup touches only the bus created by this connection");
            Check(requests.Any(r => r.Contains(DualSenseWire.DeviceType)), "audio-capable persona is requested before stream setup");
        } finally {
            stop.Cancel(); listener.Stop(); await server;
            try { await Task.WhenAll(handlers); } catch (OperationCanceledException) { }
        }
        return passed;
    }

    private static async Task CheckLowLatencyAsync(Action<bool, string> check)
    {
        long tick = Stopwatch.Frequency;
        var buffer = new ViiperInputBuffer();
        var axes = new XboxReport { LeftX = 1234, RightY = 5678 };
        var moving = new MotionState(new(7, 0, 0), new(0, 1, 0), tick);
        check(buffer.Update(axes, tick, tick) && !buffer.HasPending && buffer.UpdateMotion(moving, tick),
            "stick-only and sensor-only changes request immediate writes without queueing button edges");
        long refreshed = tick + Stopwatch.Frequency / 10;
        check(!buffer.Update(axes, refreshed, refreshed) &&
            !buffer.UpdateMotion(moving with { ReceivedAt = refreshed }, refreshed) &&
            buffer.Take(refreshed + Stopwatch.Frequency / 10) is { ReceivedAt: var at, Motion.Gyroscope.X: 7 } && at == refreshed,
            "identical values refresh timestamps without a second wake or premature gyro expiry");
        long expired = refreshed + Stopwatch.Frequency / 5;
        check(buffer.Take(expired).Motion?.Gyroscope == default(MotionVector) &&
            buffer.UpdateMotion(moving with { ReceivedAt = expired }, expired) &&
            buffer.Take(expired).Motion?.Gyroscope.X == 7, "the same gyro value wakes again after expiry");
        check(buffer.UpdateMotion(null, expired) && !buffer.UpdateMotion(null, expired),
            "motion clear wakes once, even without a new controls report");
        buffer.Update(new() { Buttons = 0x1000 }, expired, expired);
        buffer.Update(default, expired, expired);
        check(!buffer.Update(axes, expired, expired) && !buffer.UpdateMotion(moving with { ReceivedAt = expired }, expired) &&
            buffer.Take(expired) is { Report.Buttons: 0x1000, Report.RightY: 5678, Motion.Gyroscope.X: 7 } &&
            buffer.Take(expired).Report.Buttons == 0, "new analog data rides queued taps without speeding through both edges");

        // Disable periodic refresh so a missing wake cannot pass by waiting for a timer.
        using var stream = new HeldStream();
        using var pad = new ViiperGamepad(0, 0, new TcpClient(), stream, Timeout.Infinite);
        using var physical = new InputStreamSession();
        var forwarded = new ConcurrentQueue<long>();
        pad.InputForwarded += forwarded.Enqueue;
        var center = new StickCalibration(new(2048, 2048), new(2047, 2047), new(2048, 2048));
        await using var pump = new ControllerInputPump(physical, pad, null, new(), new(), new(),
            [center, center], (_, _, _) => { }, () => { });
        async Task<byte[]> Body(int index) {
            await HapticChecks.Until(() => stream.Bodies.Count > index);
            return stream.Bodies.ElementAt(index);
        }
        await stream.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        for (int x = 2048; x < 4095; x += 32)
            pump.ReceiveNative([0, 0x14, 0, 0, 0, (byte)x, (byte)(x >> 8), 128, 0, 8, 128], Stopwatch.GetTimestamp());
        long native = Stopwatch.GetTimestamp();
        pump.ReceiveNative([0, 0x14, 0, 0, 0, 255, 15, 128, 0, 8, 128], native);
        stream.Resume.TrySetResult();
        check((await Body(1))[0] == 127, "a stick burst wakes the actual writer without a timer and forwards only its latest position");

        byte[] packet = new byte[63];
        packet[0] = 1; packet[4] = 8; packet[53] = 16; packet[54] = 100;
        new byte[] { 255, 15, 128, 0, 8, 128 }.CopyTo(packet, 10);
        check(pump.ReceiveCommon(packet, Stopwatch.GetTimestamp()), "the secondary FD2 channel supplies motion");
        var motion = await Body(2);
        check(motion[0] == 127 && motion[4] == 0 && BinaryPrimitives.ReadInt16LittleEndian(motion.AsSpan(21)) == 112,
            "an independent gyro update wakes the writer without taking button ownership");

        pump.SelectCommon(true);
        check((await Body(3)).SequenceEqual(DualSenseWire.Input(default)), "source handover sends an immediate neutral barrier");
        packet[0]++; packet[54] = 200;
        long common = Stopwatch.GetTimestamp();
        check(pump.ReceiveCommon(packet, common), "the primary FD2 channel supplies controls and motion");
        var combined = await Body(4);
        check(combined[0] == 127 && combined[4] == 0x20 && BinaryPrimitives.ReadInt16LittleEndian(combined.AsSpan(21)) == 224,
            "the first submitted packet for a shared notification contains its stick, press and matching gyro");
        packet[0]++; packet[54] = 50;
        long gyro = Stopwatch.GetTimestamp();
        pump.ReceiveCommon(packet, gyro);
        check(BinaryPrimitives.ReadInt16LittleEndian((await Body(5)).AsSpan(21)) == 56,
            "the next gyro change wakes independently of unchanged controls with no extra split packet");
        physical.End("test link loss", lost: true);
        check((await Body(6)).SequenceEqual(DualSenseWire.Input(default)) && forwarded.SequenceEqual(new[] { native, common, gyro }),
            "link loss clears the wire and host timing counts only physical control frames");
    }

    private sealed class NonPumpingContext : SynchronizationContext { public override void Post(SendOrPostCallback callback, object? state) { } }
    private sealed class HeldStream : MemoryStream
    {
        public readonly ConcurrentQueue<(int Buttons, int Dpad, int Gyro)> Packets = new();
        public readonly ConcurrentQueue<byte[]> Bodies = new();
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var body = buffer.Span[DualSenseWire.HeaderSize..];
            Bodies.Enqueue(body.ToArray());
            Packets.Enqueue((BinaryPrimitives.ReadInt32LittleEndian(body[4..]), body[8], BinaryPrimitives.ReadInt16LittleEndian(body[21..])));
            if (Started.TrySetResult()) await Resume.Task.WaitAsync(cancellationToken);
        }
    }
}
