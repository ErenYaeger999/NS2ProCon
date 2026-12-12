using System.Buffers.Binary;
using System.Diagnostics;
using NS2Pro.App.Services;
using NS2Pro.Core;

internal static class RearInputChecks
{
    public static int Run() => RunAsync().GetAwaiter().GetResult();

    private static async Task<int> RunAsync()
    {
        int passed = 0;
        void Check(bool ok, string description) {
            if (!ok) throw new Exception("Rear button input: " + description);
            passed++;
        }
        Check(new AppSettings().RearButtons == default && AppSettings.FromJson("{}").RearButtons == default,
            "fresh and existing profiles leave both back buttons unbound");
        var invalid = AppSettings.FromJson("""{"RearButtons":{"GL":99,"GR":2},"RumbleEnabled":false}""");
        Check(invalid.RearButtons == new RearButtonMapping(RearButtonTarget.None, RearButtonTarget.B) &&
            !invalid.RumbleEnabled && invalid.LoadWarning is null, "normalize only the invalid stored binding");
        invalid.RearButtons = new(RearButtonTarget.LS, (RearButtonTarget)(-1));
        Check(invalid.RearButtons == new RearButtonMapping(RearButtonTarget.LS, RearButtonTarget.None),
            "invalid runtime targets are also ignored");

        string path = Path.Combine(Path.GetTempPath(), $"ns2pro-rear-{Guid.NewGuid():N}.json");
        try {
            var profile = AppSettings.Load(path);
            profile.Layout = ButtonLayout.Positions;
            profile.Deadzone = .12;
            profile.RearButtons = new(RearButtonTarget.LS, RearButtonTarget.ZR);
            profile.Save();
            var restored = AppSettings.Load(path);
            Check(restored.LoadWarning is null && restored.GetInputSettings() ==
                (ButtonLayout.Positions, .12, new RearButtonMapping(RearButtonTarget.LS, RearButtonTarget.ZR)),
                "both assignments and the layout survive a real settings round trip");
            restored.RearButtons = default;
            restored.Save();
            Check(AppSettings.Load(path).RearButtons == default, "removing bindings persists");
        } finally { File.Delete(path); }

        foreach (bool common in new[] { false, true }) await CheckPumpAsync(common, Check);
        return passed;
    }

    private static async Task CheckPumpAsync(bool common, Action<bool, string> check)
    {
        long now = Stopwatch.GetTimestamp();
        long Time() => Interlocked.Read(ref now);
        long Advance(int ms = 15) => Interlocked.Add(ref now, Stopwatch.Frequency * ms / 1000);
        var timeout = TimeSpan.FromSeconds(3);
        var settings = new AppSettings { RearButtons = new(RearButtonTarget.A, RearButtonTarget.ZL) };
        var centered = new StickCalibration(new(2048, 2048), new(2048, 2048), new(2048, 2048));
        var pad = new Pad();
        using var stream = new InputStreamSession(timestamp: Time);
        var motion = new MotionSession(timestamp: Time);
        ControllerInput? shown = null;
        await using var pump = new ControllerInputPump(stream, pad, null, motion, new(), settings,
            [centered, centered], (input, _, _) => shown = input, () => { }, Time);
        if (common) pump.SelectCommon(true);
        uint sequence = 0;
        void Frame(bool a = false, bool b = false, bool gl = false, bool gr = false, bool home = false,
            bool zl = false, bool duplicate = false, long? queuedAt = null)
        {
            if (stream.Source == InputReportSource.Native) {
                pump.ReceiveNative([0, 0x14, (byte)((a ? 2 : 0) | (b ? 1 : 0)), (byte)(zl ? 32 : 0),
                    (byte)((gl ? 8 : 0) | (gr ? 4 : 0) | (home ? 1 : 0)), 0, 8, 128, 0, 8, 128], queuedAt ?? Advance());
                return;
            }
            byte[] packet = new byte[63];
            BinaryPrimitives.WriteUInt32LittleEndian(packet, duplicate ? sequence : ++sequence);
            packet[4] = (byte)((a ? 8 : 0) | (b ? 4 : 0)); packet[5] = (byte)(home ? 16 : 0);
            packet[6] = (byte)(zl ? 128 : 0); packet[7] = (byte)((gl ? 2 : 0) | (gr ? 1 : 0));
            new byte[] { 0, 8, 128, 0, 8, 128 }.CopyTo(packet, 10);
            packet[53] = 16; packet[54] = 20;
            pump.ReceiveCommon(packet, queuedAt ?? Advance());
        }
        RearButtonCapture Begin() => pump.BeginRearButtonCapture() ?? throw new Exception("Cannot begin capture");
        check(pump.BeginRearButtonCapture() is null, "no recording before live input");
        Frame(gl: true);
        check(pad.Last.Buttons == 0x1000 && shown is { ExtraButtons: 8, RightButtons: 0 } &&
            pump.RecentPress?.ExtraButtons == 8, "the mapped output keeps the real GL in the preview");
        settings.Layout = ButtonLayout.Positions;
        Frame(gl: true, gr: true);
        check(pad.Last.Buttons == 0x2000 && pad.Last.LeftTrigger == 255, "both mappings follow the current layout");
        settings.RearButtons = new(RearButtonTarget.ZL, RearButtonTarget.B);
        Frame(gl: true);
        check(pad.Last.Buttons == 0 && pad.Last.LeftTrigger == 255, "next frame uses updated bindings");

        long beforeStart = Advance(); Advance();
        using var recording = Begin();
        int writes = pad.Writes;
        long reports = stream.Snapshot.Reports;
        check(pad.Last.Equals(default(XboxReport)) && pad.Motion is null && pump.BeginRearButtonCapture() is null,
            "recording starts with a neutral barrier and has a single owner");
        Frame(queuedAt: beforeStart); Frame(a: true); Frame();
        check(!recording.Result.IsCompleted, "a release queued before recording cannot arm a held key");
        Frame(a: true); Frame(a: true, b: true); Frame(b: true); Frame();
        Frame(gl: true); Frame(); Frame(gr: true, a: true); Frame(a: true); Frame();
        Frame(home: true); Frame(a: true); Frame(); Frame(a: true); Frame(b: true); Frame();
        check(!recording.Result.IsCompleted && pad.Writes == writes && pad.Motion is null &&
            stream.Snapshot.Reports > reports && pump.Receiving && (!common || motion.Status.Samples > 0),
            "held, extra and overlapping keys never escape to the game or interrupt report processing");
        Frame(a: true);
        if (common) Frame(duplicate: true);
        check(!recording.Result.IsCompleted && pad.Writes == writes && shown is { RightButtons: 2, Xbox.Buttons: 0 },
            "only an accepted release confirms the physical key");
        Frame();
        check(await recording.Result.WaitAsync(timeout) == RearButtonTarget.A && pad.Last.Buttons == 0,
            "capture returns physical A under the position preset");
        using var trigger = Begin();
        recording.Dispose();
        Frame(); Frame(zl: true); Frame();
        check(await trigger.Result.WaitAsync(timeout) == RearButtonTarget.ZL, "an old handle cannot cancel a new trigger capture");

        using var cancelled = Begin();
        Frame(); Frame(a: true);
        long beforeCancel = Advance(); Advance();
        cancelled.Dispose(); cancelled.Dispose();
        Frame(queuedAt: beforeCancel); Frame(a: true); Frame(gl: true);
        check(await cancelled.Result.WaitAsync(timeout) == RearButtonTarget.None && pad.Last.Equals(default(XboxReport)),
            "cancel is idempotent and drains a held key before resuming");
        Frame(); Frame(gl: true);
        check(pad.Last.LeftTrigger == 255, "normal mapped input resumes after a full release");

        using var stale = Begin();
        Frame(); Frame(a: true); Advance(1050);
        check(await stale.Result.WaitAsync(timeout) == RearButtonTarget.None && !pump.Receiving &&
            pump.BeginRearButtonCapture() is null, "the independent watchdog cancels recording on stalled input");
        Frame(a: true);
        check(pad.Last.Buttons == 0, "the first frame after a gap cannot replay the recorded press");
        Frame();
        using var switchSource = Begin();
        Frame(); Frame(b: true);
        pump.Pause(); pump.SelectCommon(!common);
        Frame(b: true);
        check(await switchSource.Result.WaitAsync(timeout) == RearButtonTarget.None && pad.Last.Buttons == 0,
            "a source change cancels capture without leaking the held key");
        Frame();
        pump.SelectCommon(common); Frame(a: true);
        check(pad.Last.Buttons == 0x2000, "an ordinary channel change has no recording gate");
        using var disconnected = Begin();
        Frame(); Frame(a: true); stream.End("test disconnect"); Frame();
        check(await disconnected.Result.WaitAsync(timeout) == RearButtonTarget.None && pump.BeginRearButtonCapture() is null,
            "disconnect abandons the candidate and ignores delayed releases");
    }

    private sealed class Pad : IGameOutput
    {
        public XboxReport Last;
        public MotionState? Motion;
        public int Writes;
        public bool FeedbackAvailable => false;
        public event Action<byte, byte>? RumbleChanged { add { } remove { } }
        public event Action<long>? InputForwarded { add { } remove { } }
        public void Update(XboxReport report, long receivedAt = 0) { Last = report; Writes++; }
        public void UpdateMotion(MotionState? state) => Motion = state;
        public void Reset() { Last = default; Motion = null; }
        public void Dispose() { }
    }
}
