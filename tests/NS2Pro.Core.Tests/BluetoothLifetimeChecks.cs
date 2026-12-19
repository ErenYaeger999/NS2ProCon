using System.Buffers.Binary;
using System.Diagnostics;
using NS2Pro.App.Services;
using NS2Pro.Core;

internal static class BluetoothLifetimeChecks
{
    public static async Task<int> RunAsync()
    {
        int passed = 0;
        void Check(bool value, string name) { if (!value) throw new Exception(name); passed++; }
        static TaskCompletionSource<T> Pending<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        static async Task<Exception?> Failure(Task task) { try { await task; return null; } catch (Exception e) { return e; } }
        var small = TimeSpan.FromMilliseconds(30);
        var generous = TimeSpan.FromSeconds(3);

        // Native Cancel can acknowledge our wait without settling the real Windows operation.
        var queue = new StatefulOperationGate();
        var notify = Pending<int>(); int starts = 0, nativeCancels = 0;
        var first = queue.RunAsync("Notify", () => { starts++; return notify.Task; }, small, default, () => nativeCancels++);
        var restore = queue.RunAsync("None", () => { starts++; return Task.FromResult(0); }, generous, default);
        Check(await Failure(first) is TimeoutException && nativeCancels == 1, "Notify timeout requests native cancellation without claiming it completed");
        Check(await Failure(restore) is IOException && starts == 1 && !queue.IsUsable && queue.FailedStage == "Notify",
            "a queued None cannot race an unresolved Notify after its deadline");
        var settlement = StatefulOperationGate.WaitForSettlementAsync(queue.WhenSettled, generous, default);
        Check(!settlement.IsCompleted, "reconnection waits for the real abandoned native request, not the expired caller wait");
        notify.SetResult(0); await Task.Yield();
        await settlement;
        Check(await Failure(queue.RunAsync("late recovery", () => { starts++; return Task.FromResult(0); }, generous, default)) is IOException && starts == 1,
            "late successful Notify never reopens the abandoned operation lane");
        var freshQueue = new StatefulOperationGate();
        Check(await freshQueue.RunAsync("new connection", () => Task.FromResult(7), generous, default) == 7,
            "a fresh connection has independent native operation ownership");
        var unending = Pending<int>();
        Check(await Failure(StatefulOperationGate.WaitForSettlementAsync(unending.Task, small, default)) is TimeoutException,
            "unsettled Windows work bounds reconnection waiting without issuing another request");
        using (var waitCancellation = new CancellationTokenSource()) {
            var waiting = StatefulOperationGate.WaitForSettlementAsync(unending.Task, generous, waitCancellation.Token);
            waitCancellation.Cancel();
            Check(await Failure(waiting) is OperationCanceledException, "the previous-request fence remains cancellable");
        }
        unending.SetException(new ObjectDisposedException("old session completed with a fault"));
        await StatefulOperationGate.WaitForSettlementAsync(unending.Task, generous, default);
        Check(unending.Task.IsCompleted, "a settled old error is observed and cannot poison a new session");

        queue = new(); var ownedLate = Pending<IDisposable>(); int released = 0;
        var discovery = queue.RunAsync("service discovery", () => ownedLate.Task, small, default,
            releaseLate: value => { value.Dispose(); released++; });
        Check(await Failure(discovery) is TimeoutException && !queue.IsUsable,
            "service discovery uses the same pending-request fence as notification writes");
        ownedLate.SetResult(new CancellationTokenSource());
        await HapticChecks.Until(() => Volatile.Read(ref released) == 1);
        Check(released == 1, "a late discovery result releases owned native resources exactly once");

        using (var allowRelease = new ManualResetEventSlim()) {
            queue = new(); ownedLate = Pending<IDisposable>(); released = 0;
            var releasing = Pending<bool>();
            discovery = queue.RunAsync("late resource cleanup", () => ownedLate.Task, small, default,
                releaseLate: value => {
                    releasing.TrySetResult(true);
                    try { allowRelease.Wait(TimeSpan.FromSeconds(5)); }
                    finally { value.Dispose(); Interlocked.Increment(ref released); }
                });
            Check(await Failure(discovery) is TimeoutException, "the abandoned discovery retains a cleanup settlement fence");
            ownedLate.SetResult(new CancellationTokenSource());
            try {
                await releasing.Task.WaitAsync(generous);
                Check(ownedLate.Task.IsCompleted && !queue.WhenSettled.IsCompleted,
                    "a completed native task cannot admit reconnection while late resource release is still running");
            } finally { allowRelease.Set(); }
            await queue.WhenSettled.WaitAsync(generous);
            Check(released == 1, "reconnection opens only after the late owned resource has been released once");
        }

        using (var cancelled = new CancellationTokenSource()) {
            cancelled.Cancel(); starts = 0;
            Check(await Failure(freshQueue.RunAsync("cancelled before factory", () => { starts++; return Task.FromResult(0); }, generous, cancelled.Token)) is OperationCanceledException && starts == 0,
                "an already-cancelled session never creates a native request");
        }
        queue = new(); var pending = Pending<int>(); var started = Pending<bool>();
        using (var cancelled = new CancellationTokenSource()) {
            var writing = queue.RunAsync("in flight", () => { started.SetResult(true); return pending.Task; }, generous, cancelled.Token);
            await started.Task; cancelled.Cancel();
            Check(await Failure(writing) is OperationCanceledException && !queue.IsUsable,
                "disconnect during native write forbids follow-up configuration on that session");
            pending.SetException(new ObjectDisposedException("late WinRT result")); await Task.Yield();
        }
        queue = new();
        Check(await Failure(queue.RunAsync<int>("disposed characteristic", () => throw new ObjectDisposedException("GATT"), generous, default)) is ObjectDisposedException && !queue.IsUsable,
            "disposed native factory is retained as the failure and closes its lane");

        // The healthy path is serialized too; the second factory cannot start eagerly.
        queue = new(); pending = Pending<int>(); starts = 0;
        first = queue.RunAsync("one", () => { starts++; return pending.Task; }, generous, default);
        var second = queue.RunAsync("two", () => { starts++; return Task.FromResult(2); }, generous, default);
        Check(starts == 1, "only one state-changing GATT operation can be in flight");
        pending.SetResult(1);
        Check(await first == 1 && await second == 2 && starts == 2 && queue.IsUsable, "settled operations admit their ordered successor");

        long now = Stopwatch.GetTimestamp();
        using var stream = new InputStreamSession(timestamp: () => now);
        now += 9 * Stopwatch.Frequency;
        stream.ArmInputDeadline();
        Check(stream.NextAction == InputStreamAction.Waiting, "device discovery time is not misclassified as a first-input timeout");
        stream.Record(InputReportSource.Native, now);
        Check(stream.NextAction == InputStreamAction.Receiving, "real native input establishes receiving state");
        now += 2 * Stopwatch.Frequency;
        Check(stream.NextAction == InputStreamAction.Waiting, "a brief gap yields waiting rather than invented low-rate input");
        now += Stopwatch.Frequency;
        Check(stream.NextAction == InputStreamAction.Recover, "a persistent gap requests one controlled recovery");
        Check(!stream.Record(InputReportSource.Common, now) && stream.Snapshot.Reports == 1, "an unselected report channel cannot steal input ownership");
        stream.Select(InputReportSource.Common);
        Check(stream.Accepts(InputReportSource.Common) && !stream.Accepts(InputReportSource.Native), "only the explicitly selected FD2 channel forwards controls");
        // FD2 remains selected while ordinary power reports are ignored for game controls.
        Check(!stream.Record(InputReportSource.Native, now) && stream.Record(InputReportSource.Common, now),
            "native power-only or late reports never discard working common input");

        // None/Notify acknowledgements alone do not prove that usable controls returned.
        using (var ackOnly = new InputStreamSession()) {
            ackOnly.Record(InputReportSource.Native, Stopwatch.GetTimestamp());
            bool recovered = await ackOnly.RecoverAsync(_ => Task.CompletedTask, _ => Task.CompletedTask, small);
            Check(!recovered && !ackOnly.IsOpen && !ackOnly.Snapshot.Recovery.Contains("恢复成功"),
                "successful CCCD ACK without a valid new input frame is a closed failed recovery");
        }
        using (var healthy = new InputStreamSession()) {
            healthy.Select(InputReportSource.Common); healthy.Record(InputReportSource.Common, Stopwatch.GetTimestamp());
            int calls = 0;
            bool recovered = await healthy.RecoverAsync(_ => { calls++; return Task.CompletedTask; }, _ => {
                calls++; healthy.Record(InputReportSource.Common, Stopwatch.GetTimestamp()); return Task.CompletedTask;
            }, generous);
            Check(recovered && calls == 2 && healthy.IsOpen && healthy.Snapshot.Recovery.Contains("恢复成功"),
                "a real FD2 frame received before Notify returns still verifies recovery");
            Check(!await healthy.RecoverAsync(_ => { calls++; return Task.CompletedTask; }, _ => Task.CompletedTask, generous) && calls == 2,
                "one physical connection never loops re-subscriptions indefinitely");
        }
        using (var wrongChannel = new InputStreamSession()) {
            wrongChannel.Select(InputReportSource.Common);
            bool recovered = await wrongChannel.RecoverAsync(_ => Task.CompletedTask, _ => {
                wrongChannel.Record(InputReportSource.Native, Stopwatch.GetTimestamp()); return Task.CompletedTask;
            }, small);
            Check(!recovered && wrongChannel.Snapshot.Reports == 0, "unselected native frames cannot falsely verify FD2 recovery");
        }

        foreach (bool failNotify in new[] { false, true }) {
            using var failing = new InputStreamSession();
            failing.Record(InputReportSource.Native, Stopwatch.GetTimestamp());
            var lane = new StatefulOperationGate(); var late = Pending<int>(); int notifyCalls = 0;
            async Task Disable(CancellationToken ct) {
                await lane.RunAsync("None", () => failNotify ? Task.FromResult(0) : late.Task, small, ct);
            }
            async Task Enable(CancellationToken ct) {
                notifyCalls++; await lane.RunAsync("Notify", () => late.Task, small, ct);
            }
            Check(await Failure(failing.RecoverAsync(Disable, Enable, generous)) is TimeoutException,
                (failNotify ? "Notify" : "None") + " timeout remains distinct from first-frame timeout");
            Check(!failing.IsOpen && !lane.IsUsable && notifyCalls == (failNotify ? 1 : 0),
                "timed-out configuration closes the session without starting an overlapping compensation");
            late.SetResult(0);
            Check(!failing.Record(InputReportSource.Native, Stopwatch.GetTimestamp()), "late native callback after failed recovery cannot revive the old session");
        }
        foreach (bool lost in new[] { false, true }) {
            using var ending = new InputStreamSession(); int enabled = 0;
            var disabled = Pending<bool>(); var unblock = Pending<bool>();
            var recovering = ending.RecoverAsync(async _ => { disabled.SetResult(true); await unblock.Task; },
                _ => { enabled++; return Task.CompletedTask; }, generous);
            await disabled.Task; ending.End(lost ? "蓝牙失联" : "用户取消", lost); unblock.SetResult(true);
            Check(await Failure(recovering) is OperationCanceledException && enabled == 0,
                "disconnect/cancel between None and Notify cannot create another GATT request");
        }
        using (var waiting = new InputStreamSession()) {
            var wait = waiting.WaitForInputAsync(0, generous, default);
            waiting.End("失联", lost: true);
            Check(await Failure(wait) is OperationCanceledException, "link loss interrupts a pending first-frame wait promptly");
        }
        using (var midNotify = new InputStreamSession()) {
            var lane = new StatefulOperationGate(); var lateNotify = Pending<int>(); var beganNotify = Pending<bool>();
            var recovery = midNotify.RecoverAsync(_ => Task.CompletedTask, async ct => {
                await lane.RunAsync("Notify", () => { beganNotify.SetResult(true); return lateNotify.Task; }, generous, ct);
            }, generous);
            await beganNotify.Task; midNotify.End("订阅期间蓝牙断开", lost: true);
            Check(await Failure(recovery) is OperationCanceledException && !lane.IsUsable && !midNotify.IsOpen,
                "disconnect inside Notify cancels recovery and quarantines its still-pending native request");
            lateNotify.SetResult(0);
            Check(!midNotify.Record(InputReportSource.Native, Stopwatch.GetTimestamp()), "a late Notify completion cannot revive a closed device's controls");
        }
        using (var midFrame = new InputStreamSession()) {
            var enabled = Pending<bool>();
            var recovery = midFrame.RecoverAsync(_ => Task.CompletedTask, _ => { enabled.SetResult(true); return Task.CompletedTask; }, generous);
            await enabled.Task; midFrame.End("首帧等待期间取消");
            Check(await Failure(recovery) is OperationCanceledException && !midFrame.Snapshot.Recovery.Contains("恢复成功"),
                "disconnect after Notify ACK cannot be mistaken for a first-frame success");
        }
        using (var disposedNotify = new InputStreamSession()) {
            var error = new ObjectDisposedException("expired GATT characteristic");
            var recovery = disposedNotify.RecoverAsync(_ => Task.CompletedTask, _ => throw error, generous);
            Check(ReferenceEquals(await Failure(recovery), error) && ReferenceEquals(disposedNotify.Failure, error) && !disposedNotify.IsOpen,
                "the reported disposed-object failure closes recovery and retains its original diagnostic exception");
        }
        using (var replacement = new InputStreamSession()) {
            stream.End("上一轮已结束"); stream.Dispose();
            Check(!stream.Record(InputReportSource.Common, ++now) && replacement.Record(InputReportSource.Native, Stopwatch.GetTimestamp()) && replacement.Snapshot.Reports == 1,
                "old callbacks after teardown never advance a replacement connection's count or source");
            stream.End("迟到的断开事件", lost: true);
            Check(stream.TransportLost && replacement.IsOpen, "late status events only affect their original session");
        }
        using (var stalledAgain = new InputStreamSession(timestamp: () => now)) {
            stalledAgain.Record(InputReportSource.Native, now);
            await stalledAgain.RecoverAsync(_ => Task.CompletedTask, _ => {
                stalledAgain.Record(InputReportSource.Native, ++now); return Task.CompletedTask;
            }, generous);
            now += 7 * Stopwatch.Frequency;
            Check(stalledAgain.NextAction == InputStreamAction.Stop && stalledAgain.Snapshot.LongestGapMilliseconds >= 7000,
                "a second persistent stall is bounded and diagnostics include the final unreturned gap");
            stalledAgain.End("已结束"); double ageAtEnd = stalledAgain.Snapshot.LastInputAgeSeconds;
            now += 100 * Stopwatch.Frequency;
            Check(stalledAgain.Snapshot.LastInputAgeSeconds == ageAtEnd, "export preserves input age at teardown rather than time spent after disconnect");
        }
        using (var neverStarted = new InputStreamSession(timestamp: () => now)) {
            now += 11 * Stopwatch.Frequency;
            Check(neverStarted.NextAction == InputStreamAction.Stop, "no first input cannot leave an indefinitely linked waiting state");
        }
        using (var errorSession = new InputStreamSession()) {
            var error = new ObjectDisposedException("WinRT GATT"); errorSession.End("底层对象已失效", lost: true, error: error);
            Check(ReferenceEquals(errorSession.Failure, error) && errorSession.Token.IsCancellationRequested,
                "transport errors retain original diagnostic detail while cancelling dependent waits");
            Check(new ConnectionAttempt { Stage = "接收游戏输入" }.Describe(error).Contains("蓝牙会话已失效"),
                "expired-session UI explains retry instead of exposing an English disposed-object message");
        }
        await CheckInputPumpAsync(Check);
        await CheckJoyPairAsync(Check);
        return passed;
    }

    private static async Task CheckJoyPairAsync(Action<bool, string> check)
    {
        check(ControllerProtocol.CoreAbi == 2, "managed bindings match the Rust ABI");
        check(ControllerProtocol.CalibrationSlots(false) == (0x1fc042u, 0x130a8u) &&
            ControllerProtocol.CalibrationSlots(true) == (0x1fc062u, 0x130e8u), "user and factory calibration slots");
        var data = Convert.FromHexString("0100037E0567200001000000000000000F00000000000000");
        foreach (var model in new[] { ControllerModel.JoyLeft, ControllerModel.JoyRight, ControllerModel.Pro }) {
            data[5] = (byte)model;
            data[10] = 0;
            var actual = ControllerProtocol.DiscoveryModel(data);
            check(actual == model && ControllerGrip.JoyPair.Accepts(actual) == (model != ControllerModel.Pro)
                && ControllerGrip.Pro.Accepts(actual) == (model == ControllerModel.Pro), "discovery separates Pro and both halves");
            data[10] = 1;
            check(ControllerProtocol.DiscoveryModel(data) == ControllerModel.Unknown, "never capture a console reconnect");
        }
        check(ControllerProtocol.DiscoveryModel([]) == ControllerModel.Unknown, "empty discovery data is harmless");
        check(MotionProtocol.RestoreReportRequest(ControllerGrip.JoyPair)[8] == 8 &&
            MotionProtocol.RestoreReportRequest(ControllerGrip.Pro)[8] == 9, "teardown restores the primary's own report");

        var settings = AppSettings.FromJson("""{"Grip":1,"JoyLeftAddress":"ab:12:34:56:78:9a","JoyRightAddress":"bad"}""");
        check(settings.Grip == ControllerGrip.JoyPair && settings.JoyLeftAddress == "AB:12:34:56:78:9A" &&
            settings.JoyRightAddress.Length == 0 && AppSettings.FromJson("""{"Grip":97}""").Grip == ControllerGrip.Pro,
            "pair configuration has independent safe defaults");
        var center = new StickCalibration(new(2048, 2048), new(1024, 1024), new(1024, 1024));
        long now = Stopwatch.Frequency * 10;
        long Time() => Interlocked.Read(ref now);
        long Advance(int ms = 10) => Interlocked.Add(ref now, Stopwatch.Frequency * ms / 1000);
        using var physical = new InputStreamSession(timestamp: Time);
        var output = new RecordingOutput();
        var motion = new MotionSession(timestamp: Time, grip: ControllerGrip.JoyPair);
        int remembered = 0;
        await using var pump = new ControllerInputPump(physical, output, null, motion, new(), settings, [center, center],
            (_,_,_) => { }, () => Interlocked.Increment(ref remembered), Time, grip: ControllerGrip.JoyPair);
        byte[] left = [1, 0x20, 8, 1, 7, 0, 8, 128];
        byte[] right = [1, 0x14, 2, 0x11, 7, 0, 8, 128];
        pump.ReceiveNative(right, Advance());
        check(!pump.Receiving && output.Buttons == 0 && remembered == 0, "a single half cannot start game input");
        pump.ReceiveCompanion(left, Advance());
        check(pump.Receiving && output.Buttons == 0x1001 && pump.Batteries == (80, 50) &&
            pump.RecentPress?.NintendoButtons == 0x130802, "both physical inputs reach one gamepad with separate power");
        check(pump.BeginRearButtonCapture() is null, "no Pro-only controls in pair mode");
        await HapticChecks.Until(() => Volatile.Read(ref remembered) == 1);

        pump.ReceiveNative(right, Advance(251));
        await HapticChecks.Until(() => output.Buttons == 0);
        check(!pump.Receiving && physical.Snapshot.Reports == 1, "one live half cannot sustain stale buttons or health");
        pump.ReceiveCompanion(left, Advance());
        check(!pump.Receiving, "both halves need fresh state after interruption");
        pump.ReceiveNative(right, Advance());
        check(pump.Receiving && output.Buttons == 0x1001, "pair can resume with fresh samples");
        long old = Time();
        pump.Pause();
        Advance();
        pump.SelectCommon(true);
        pump.ReceiveCompanion(left, old);
        var common = new byte[63];
        common[4] = 8; common[14] = 8; common[15] = 128; common[53] = 16; common[55] = 64;
        pump.ReceiveCommon(common, Advance());
        check(!pump.Receiving && output.Buttons == 0, "a stale companion notification cannot populate a new FD2 epoch");
        pump.ReceiveCompanion(left, Advance());
        common[0]++;
        check(pump.ReceiveCommon(common, Advance()) && output.Buttons == 0x1001 && output.Motion?.Gyroscope.X == 1000 &&
            pump.Batteries == (80, 50), "FD2 supplies right controls and motion alongside live native left controls");
        check(!pump.ReceiveCommon(common, Advance()), "FD2 duplicates are rejected before merging");
        physical.End("disconnect", lost: true);
        await HapticChecks.Until(() => output.Buttons == 0 && output.Motion is null);
        pump.ReceiveCompanion(left, Advance());
        check(!pump.Receiving && output.Buttons == 0 && remembered == 1, "late input cannot revive a closed pair");
        var packet = HapticProtocol.EncodeBluetooth(new(new(.7,0), new(0,.3)), 0x17, 1);
        check(JoyConSession.Rumble(packet, true).AsSpan(1).SequenceEqual(packet.AsSpan(1,16)) &&
            JoyConSession.Rumble(packet, false).AsSpan(1).SequenceEqual(packet.AsSpan(17,16)), "two independent 17-byte writes");
    }

    private static async Task CheckInputPumpAsync(Action<bool, string> check)
    {
        long now = Stopwatch.GetTimestamp();
        long Time() => Interlocked.Read(ref now);
        long Advance(int ms = 10) => Interlocked.Add(ref now, Stopwatch.Frequency * ms / 1000);
        static byte[] Common(uint sequence, byte buttons, bool sensors = true) {
            byte[] packet = new byte[sensors ? 63 : 16];
            BinaryPrimitives.WriteUInt32LittleEndian(packet, sequence);
            packet[4] = buttons;
            if (sensors) { packet[53] = 16; packet[54] = 20; }
            return packet;
        }
        var centered = new StickCalibration(new(2048, 2048), new(2048, 2048), new(2048, 2048));
        var timeout = TimeSpan.FromSeconds(3);
        foreach (bool common in new[] { false, true }) {
            using var stream = new InputStreamSession(timestamp: Time);
            var motion = common ? new MotionSession(timestamp: Time) : null;
            var output = new RecordingOutput();
            int remembered = 0;
            await using var rumble = new HapticSession((_, _) => Task.CompletedTask, true, 1);
            await using var pump = new ControllerInputPump(stream, output, rumble, motion, new(), new(),
                [centered, centered], (_, _, _) => { }, () => Interlocked.Increment(ref remembered));
            uint sequence = 0;
            void Press(long at) {
                if (common) pump.ReceiveCommon(Common(++sequence, 8), at);
                else pump.ReceiveNative([0, 0x14, 0x22, 0x20, 0x11, 0, 0, 0, 0, 0, 0], at);
            }
            if (common) pump.SelectCommon(true);
            check(remembered == 0, "subscription or channel selection alone never remembers a controller");
            Press(Advance());
            check(pump.Receiving && output.Buttons == 0x1000 && rumble.Status.Ready &&
                (!common || output.Motion is not null), "the first frame reaches all selected outputs");
            if (!common) {
                check(pump.RecentPress is { ExtraButtons: 0x11, Xbox.LeftTrigger: 255, Xbox.RightTrigger: 255 },
                    "the recent physical press includes unmapped keys and digital triggers");
                pump.ReceiveNative([0, 0x14, 0x20, 0, 0, 0, 0, 0, 0, 0, 0], Advance());
                check(pump.RecentPress?.Xbox.Buttons == 0x1000 && output.Buttons == 0,
                    "a held trigger does not mask a released tap in the recent-press preview");
                Press(Advance());
            }
            int resets = output.Resets;
            // No foreground control loop is running, as during blocked FD2 startup.
            Advance(1050);
            await HapticChecks.Until(() => output.Resets > resets);
            check(!pump.Receiving && output.Buttons == 0 && output.Motion is null && !rumble.Status.Ready &&
                pump.RecentPress is null, "independent input expiry neutralizes controls, motion and rumble during startup");

            Press(Advance());
            var none = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var notify = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var beganNotify = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            long before = stream.Snapshot.Reports;
            var recovery = pump.RecoverAsync(_ => none.Task, _ => { beganNotify.TrySetResult(); return notify.Task; }, timeout);
            long stale = Advance();
            Press(stale);
            check(output.Buttons == 0 && !rumble.Status.Ready && stream.Snapshot.Reports == before && !recovery.IsCompleted,
                "None first clears output and cannot receive a late pressed button");
            Advance();
            none.SetResult();
            await beganNotify.Task.WaitAsync(timeout);
            Press(stale);
            check(output.Buttons == 0 && stream.Snapshot.Reports == before,
                "a callback entered before Notify cannot cross the pause boundary by waiting behind a lock");
            Press(Advance());
            check(output.Buttons == 0x1000 && stream.Snapshot.Reports == before + 1 && !recovery.IsCompleted,
                "a new pressed frame may arrive while Notify is waiting for its ACK");
            resets = output.Resets;
            Advance(1100);
            await HapticChecks.Until(() => output.Resets > resets);
            check(output.Buttons == 0 && output.Motion is null && !rumble.Status.Ready && !recovery.IsCompleted,
                "a blocked Notify never suspends the independent stale-output deadline");
            notify.SetResult();
            check(!recovery.IsCompleted, "a now-expired early notification cannot alone prove fresh input");
            Press(Advance());
            check(await recovery.WaitAsync(timeout) && pump.Receiving, "effective new input completes the recovery");
            stream.End("cancel during input");
            await HapticChecks.Until(() => output.Buttons == 0);
            Press(Advance());
            check(output.Buttons == 0 && pump.RecentPress is null, "late input cannot revive a cancelled pump");
            await HapticChecks.Until(() => Volatile.Read(ref remembered) != 0);
            check(remembered == 1, "a first input is remembered once across recovery");
        }

        using var fd2 = new InputStreamSession(timestamp: Time);
        var sensor = new MotionSession(timestamp: Time);
        var gamepad = new RecordingOutput();
        await using var receiver = new ControllerInputPump(fd2, gamepad, null, sensor, new(), new(),
            [centered, centered], (_, _, _) => { }, () => { });
        receiver.SelectCommon(true);
        check(receiver.ReceiveCommon(Common(12, 0), Advance()), "valid FD2 release reaches IMU and controls");
        receiver.ReceiveCommon(Common(11, 8), Advance());
        receiver.ReceiveCommon(Common(12, 8), Advance());
        check(gamepad.Buttons == 0 && fd2.Snapshot.Reports == 1 && sensor.Status.Samples == 1 &&
            fd2.Snapshot.LastInputAgeSeconds > 0, "reordered and duplicate FD2 cannot re-press a released button or refresh health");
        receiver.ReceiveCommon(Common(13, 8, sensors: false), Advance());
        check(gamepad.Buttons == 0x1000 && sensor.Status.Samples == 1,
            "control-only FD2 forwards buttons without inventing a sensor sample");
        receiver.ReceiveCommon(Common(14, 0), Advance());
        check(gamepad.Buttons == 0 && receiver.RecentPress?.Xbox.Buttons == 0x1000,
            "the UI retains a short physical press without extending its game output");
        receiver.ReceiveCommon(Common(15, 8), Time() - Stopwatch.Frequency);
        check(gamepad.Buttons == 0 && fd2.Snapshot.Reports == 3, "a callback stalled before decoding cannot overwrite fresh input");
        check(receiver.ReceiveCommon(Common(uint.MaxValue, 8), Advance(200)) &&
            receiver.ReceiveCommon(Common(0, 0), Advance()) && gamepad.Buttons == 0, "a gap resets the counter and rollover remains valid");
        Advance(1001);
        check(receiver.RecentPress is null, "recent press expires on the physical clock without UI polling");
        var held = Common(1, 8);
        check(receiver.ReceiveCommon(held, Advance()) && gamepad.Buttons == 0x1000, "the first fresh FD2 press reaches the game");
        long reports = fd2.Snapshot.Reports, samples = sensor.Status.Samples;
        for (int i = 0; i < 400; i++) receiver.ReceiveCommon(held, Advance(15));
        check(fd2.Snapshot.Reports == reports && sensor.Status.Samples == samples && fd2.NextAction == InputStreamAction.Recover,
            "six seconds of continuous duplicate notifications cannot periodically reset the counter or postpone recovery");
        await HapticChecks.Until(() => gamepad.Buttons == 0 && gamepad.Motion is null);
        check(!receiver.Receiving && receiver.RecentPress is null, "a frozen FD2 press expires even while duplicate callbacks keep arriving");
        check(receiver.ReceiveCommon(Common(0, 0), Advance(200)) && receiver.Receiving,
            "a genuine notification gap permits the controller sequence to restart after duplicates");
        receiver.Pause();
        receiver.ReceiveCommon(Common(1, 8), Advance());
        receiver.SelectCommon(false);
        receiver.ReceiveCommon(Common(2, 8), Advance());
        check(gamepad.Buttons == 0 && receiver.RecentPress is null, "a channel handover never revives old FD2 control frames");
    }

    private sealed class RecordingOutput : IGameOutput
    {
        public volatile int Buttons, Resets;
        public volatile MotionState? Motion;
        public bool FeedbackAvailable => false;
        public event Action<byte, byte>? RumbleChanged { add { } remove { } }
        public event Action<long>? InputForwarded { add { } remove { } }
        public void Update(XboxReport report, long receivedAt = 0) => Buttons = report.Buttons;
        public void UpdateMotion(MotionState? state) => Motion = state;
        public void Reset() { Buttons = 0; Motion = null; Resets++; }
        public void Dispose() { }
    }
}
