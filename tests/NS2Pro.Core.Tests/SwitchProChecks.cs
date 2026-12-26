using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using NS2Pro.App.Services;
using NS2Pro.Core;

internal static class SwitchProChecks
{
    internal static async Task<int> RunAsync()
    {
        int count = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception("Switch 2 Pro: " + reason);
            count++;
        }
        const GameOutputMode ns = GameOutputMode.Switch2Pro, ps = GameOutputMode.DualSenseExperimental;
        var settings = AppSettings.FromJson("""{"Layout":0,"PreferNativeHaptics":true,"DualSenseMotionEnabled":false}""");
        Check(settings.RequestedOutput == ps && settings.LayoutFor(ps) == ButtonLayout.Labels &&
            !settings.MotionEnabled(ps) && settings.MotionEnabled(ns), "existing PS preference survives, independent sensors");
        settings.Layout = ButtonLayout.Positions;
        settings.RequestedOutput = ns;
        settings = AppSettings.FromJson(JsonSerializer.Serialize(settings));
        Check(settings.RequestedOutput == ns && settings.LayoutFor(ns) == ButtonLayout.Labels &&
            settings.LayoutFor(ps) == ButtonLayout.Labels && settings.LayoutFor(GameOutputMode.Xbox) == ButtonLayout.Positions,
            "each output retains its own layout, with native Nintendo fixed");
        Check(AppSettings.FromJson("""{"RequestedOutput":2,"OutputMode":1,"PreferNativeHaptics":true}""").RequestedOutput == ns &&
            AppSettings.FromJson("""{"RequestedOutput":85}""").RequestedOutput == GameOutputMode.Xbox,
            "explicit selection outranks old fields and unknown values recover");

        var center = new StickCalibration(new(2048, 2048), new(2047, 2047), new(2048, 2048));
        ControllerInput Decode(uint mask, RearButtonMapping rear = default) =>
            ControllerProtocol.Decode([0, 0, (byte)mask, (byte)(mask >> 8), (byte)(mask >> 16), 0, 8, 128, 0, 8, 128],
                center, center, ButtonLayout.Positions, 0, rear);
        byte[] common = new byte[63];
        new byte[] { 0, 8, 128, 0, 8, 128 }.CopyTo(common, 10);
        int[] source = [2,3,0,1,6,7,9,10,16,18,19,17,22,23,8,11,12,13,24,25,14];
        for (int bit = 0; bit < source.Length; bit++) {
            uint key = 1u << bit;
            var state = Decode(key);
            BinaryPrimitives.WriteUInt32LittleEndian(common.AsSpan(4), 1u << source[bit]);
            var fd2 = ControllerProtocol.DecodeCommon(common, center, center, ButtonLayout.Labels, 0, 0);
            var bytes = SwitchProWire.Input(state.NintendoButtons, state.Xbox, null);
            Check(BinaryPrimitives.ReadUInt32LittleEndian(bytes) == key && fd2.NintendoButtons == key,
                "native and common transports agree on Nintendo bit " + bit);
        }
        Check(Decode(0xff0000).NintendoButtons == 0x1f0000, "headset and reserved bits not advertised");
        Check(Decode(0x0c0000, new(RearButtonTarget.A, RearButtonTarget.None)).NintendoButtons == 0x040002,
            "bound GL replaces its own bit, unassigned GR is independent");
        Check(Decode(0x0c0002, new(RearButtonTarget.A, RearButtonTarget.A)).NintendoButtons == 2 &&
            Decode(0x080100, new(RearButtonTarget.Up, RearButtonTarget.None)).NintendoButtons == 0,
            "duplicate or opposing rear assignments follow the same policy as Xbox");

        byte[] neutral = [0,0,0,0, 0,8,0,8,0,8,0,8, 0,0,0,0,0,16, 0,0,0,0,0,0];
        Check(SwitchProWire.Input(0, default, null).SequenceEqual(neutral), "24 bytes, centered sticks and idle gravity");
        byte[] raw = [0x12,0x01,0x23,0xff,0x00,0x10,0x34,0x01,0xdd,0xff,0xe0,0x00];
        raw.CopyTo(common, 48);
        var sensor = MotionProtocol.Decode(common)!;
        long now = Stopwatch.GetTimestamp();
        var sample = new MotionState(sensor.Gyroscope, sensor.Acceleration, now);
        var axes = new XboxReport { Buttons = ushort.MaxValue, LeftX = -32767, LeftY = 32767, RightY = short.MinValue };
        var payload = SwitchProWire.Input(2, axes, sample);
        Check(payload.Length == 24 && payload.AsSpan(0, 12).SequenceEqual(new byte[]{2,0,0,0, 0,0,255,15,0,8,0,0}) &&
            payload.AsSpan(12).SequenceEqual(raw), "12-bit axes and all accelerometer/gyro bytes round trip without Xbox face bits");

        var buffer = new ViiperInputBuffer();
        buffer.Update(default, now, now, 0x100000);
        buffer.Update(default, now, now);
        Check(buffer.Take(now).NativeButtons == 0x100000 && buffer.Take(now).NativeButtons == 0,
            "short C presses survive the digital queue");
        buffer.UpdateMotion(sample, now);
        Check(buffer.Take(now + Stopwatch.Frequency).Motion?.Gyroscope == default(MotionVector), "stale angular velocity expires");
        buffer.Update(default, now, now, 0x10000);
        buffer.Reset();
        Check(buffer.Take(now).NativeButtons == 0 && buffer.Take(now).Motion == null, "reset discards keys and motion");

        var frame = new HapticFrame(new(.32,.08,278,393), new(.5,.2,264,350));
        var feedback = new byte[34];
        HapticProtocol.EncodeBluetooth(frame, 12, 1).AsSpan(1).CopyTo(feedback);
        feedback[32] = 2;
        Check(SwitchProWire.Feedback(feedback) is null, "LED-only feedback does not renew rumble");
        feedback[32] = 3;
        Check(SwitchProWire.Feedback(feedback) == frame, "separate left/right carriers and amplitude");
        var malformed = feedback.ToArray();
        malformed[0] = 0xff;
        malformed.AsSpan(17,5).Fill(255);
        Check(SwitchProWire.Feedback(malformed) is { Left.IsSilent:true, Right.LowAmplitude:1, Right.HighAmplitude:1 },
            "unsupported operations are silent and amplitudes respect the existing ceiling");
        // RenHDrum 0.6.0 renhdrum_pro2_build_report, generated with a 450 ceiling
        // and three different 5 ms inputs per side. VIIPER drops the USB report ID.
        var ren = Convert.FromHexString("71B825F09304D749E01609F06D00990D71BE49701709DC6D80990DF491201B120100");
        var native = SwitchProWire.Feedback(ren)!.Value;
        var bluetooth = HapticProtocol.EncodeBluetooth(native, 1, 1);
        Check(!native.IsSilent && bluetooth[0] == 0 && bluetooth.AsSpan(1).SequenceEqual(ren.AsSpan(0, 32)),
            "HD Rumble 2 preserves six generated samples at full master strength");

        // Independent USB vectors. The first 5 ms is silent, with different carriers
        // and strengths later. The two-sample hand has junk in its unused slot.
        byte[] burst = [
            0x7f, 0,0,0,0,0, 0x12,0x81,0x72,0x18,0x14, 0x09,0x51,0x50,0x93,0x66,
            0x62, 0,0,0,0,0, 0x1a,0x71,0x53,0x14,0x19, 255,255,255,255,255,
            1,0
        ];
        var timeline = SwitchProWire.Feedback(burst)!.Value;
        Check(!timeline.IsSilent && !timeline.Left.IsSilent && !timeline.Right.IsSilent,
            "later samples keep the whole frame active");
        byte[] expected = [
            0, 0x71, 0,0,0,0,0, 0x12,0x41,0x71,0x18,0x0a, 0x09,0x29,0x50,0x53,0x33,
            0x61, 0,0,0,0,0, 0x1a,0xb9,0x51,0x94,0x0c, 0,0,0,0,0
        ];
        Check(HapticProtocol.EncodeBluetooth(timeline, 0x21, .5).SequenceEqual(expected),
            "fresh sequence, independent counts, per-sample gain, cleared unused slot");
        var triple = burst.ToArray();
        triple[16] = 0x70;
        var both = SwitchProWire.Feedback(triple)!.Value;
        var limited = HapticProtocol.EncodeBluetooth(both, 0, .5);
        Check(limited[17] == 0x70 && limited.AsSpan(28).SequenceEqual(new byte[] {0xff,0xe9,0xf3,0x9f,0x3e}),
            "third sample on the right is subject to frequency and amplitude ceilings");
        var silent = HapticProtocol.EncodeBluetooth(both, 0, 0);
        silent.AsSpan(1).CopyTo(triple);
        Check(SwitchProWire.Feedback(triple) is { IsSilent: true }, "three-sample stop silences every band");
        burst[0] = 0x40; burst[16] = 0x50;
        Check(SwitchProWire.Feedback(burst) is { IsSilent: true }, "disabled and unadvertised slots cannot energize a motor");

        var writes = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        await using (var haptics = new HapticSession((bytes, _) => { writes.Enqueue(bytes); return Task.CompletedTask; }, true, .5, nintendo: true)) {
            haptics.SetInputAvailable(true);
            await HapticChecks.Until(() => !writes.IsEmpty);
            haptics.SubmitRich(timeline);
            await HapticChecks.Until(() => writes.Any(p => (p[1] & 0xf0) == 0x70));
            await HapticChecks.Until(() => (writes.Last()[1] & 0xf0) == 0x50);
            Check(writes.Count(p => (p[1] & 0xf0) == 0x70) == 1 && writes.Last().AsSpan(2, 15).IndexOfAnyExcept((byte)0) == -1,
                "one authored burst is not replayed during the native lease and ends with a stop");
        }
        var badFlag = new byte[34]; badFlag[32] = 4;
        foreach (byte[] invalid in new[] { new byte[33], new byte[35], badFlag }) {
            try { SwitchProWire.Feedback(invalid); throw new Exception("Unexpected feedback accepted"); }
            catch (InvalidDataException) { count++; }
        }

        // Exercise the actual pump and the two independent TCP directions, including a split feedback frame.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var peer = await listener.AcceptTcpClientAsync();
        using var pad = new ViiperGamepad(0, 0, client, client.GetStream(), Timeout.Infinite, nintendo:true);
        using var session = new InputStreamSession();
        await using var pump = new ControllerInputPump(session, pad, null, null, new(), settings,
            [center,center], (_,_,_) => {}, () => {});
        var channel = peer.GetStream();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        async Task<byte[]> Read()
        {
            var data = new byte[24];
            await channel.ReadExactlyAsync(data, deadline.Token);
            return data;
        }
        Check((await Read()).SequenceEqual(neutral), "no VPCM or metadata on attachment");
        pump.ReceiveNative([0, 0x14, 2, 0, 0x13, 0, 8, 128, 0, 8, 128], Stopwatch.GetTimestamp());
        Check(BinaryPrimitives.ReadUInt32LittleEndian(await Read()) == 0x130002, "pump sends physical A plus HOME, Capture and C");
        var active = new TaskCompletionSource<HapticFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pad.NativeHaptics += value => { if (value.IsSilent) stopped.TrySetResult(); else active.TrySetResult(value); };
        await channel.WriteAsync(feedback.AsMemory(0,7));
        await channel.WriteAsync(feedback.AsMemory(7));
        Check(await active.Task.WaitAsync(deadline.Token) == frame, "fragmented feedback reaches the haptic path");
        active = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await channel.WriteAsync(triple);
        await stopped.Task.WaitAsync(deadline.Token);
        stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        burst[0] = 0x7f; burst[16] = 0x62;
        await channel.WriteAsync(burst);
        Check(await active.Task.WaitAsync(deadline.Token) == timeline, "multi-sample feedback reaches the same native stream");
        var stop = new byte[34]; stop[32] = 1;
        await channel.WriteAsync(stop);
        await stopped.Task.WaitAsync(deadline.Token);
        pad.Reset();
        Check((await Read()).SequenceEqual(neutral), "stop feedback and neutral barrier");
        await channel.WriteAsync(badFlag);
        await HapticChecks.Until(() => !pad.FeedbackAvailable);
        Check(!pad.FeedbackAvailable, "invalid feedback disconnects instead of shifting packet boundaries");
        return count;
    }
}
