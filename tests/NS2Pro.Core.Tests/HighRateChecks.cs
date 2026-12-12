using System.Diagnostics;
using NS2Pro.Core;
using NS2Pro.App.Services;

internal static class HighRateChecks
{
    private sealed class Lease(Action end) : IDisposable { public void Dispose() => end(); }

    // All clock values and notifications are synthetic. No WinRT or hardware.
    private sealed class Link : IDisposable
    {
        private long now = Stopwatch.Frequency * 10;
        private readonly CancellationTokenSource lifetime = new();
        private readonly InputPerformance performance = new();
        public readonly ConnectionPreference Policy;
        public readonly List<string> Events = [], Logs = [];
        public ushort Interval = 12;
        public bool Reject, Throw, DenyRead, CancelOnRequest, FailRestore;
        public int Reads, Live, Peak;

        public Link(bool enabled = true, bool supported = true, bool interrupted = false)
        {
            Policy = new(enabled, supported, interrupted, Request, Read, lifetime.Token, Logs.Add, () => now);
            Observe();
        }

        private ushort Read()
        {
            Reads++;
            return DenyRead ? throw new IOException("unavailable") : Interval;
        }

        private IDisposable? Request(bool fast)
        {
            var name = fast ? "test" : "normal";
            Events.Add("+" + name);
            if (fast && CancelOnRequest) lifetime.Cancel();
            if (fast && Throw) throw new IOException("rejected");
            if (fast ? Reject : FailRestore) return null;
            Peak = Math.Max(Peak, ++Live);
            return new Lease(() => { Live--; Events.Add("-" + name); });
        }

        public void Observe(double age = 0) => Policy.Observe(new(true, InputReportSource.Common,
            100, 0, 100, age, 25, "", ""), performance);

        public void Window(int reports, ushort units, int seconds = 2, int silentMs = 0)
        {
            now += seconds * Stopwatch.Frequency;
            Interval = units;
            long span = Stopwatch.Frequency * (2000 - silentMs) / 1000;
            for (int i = 1; i <= reports; i++)
                performance.RecordReport(now - span + span * i / reports);
            Observe();
        }
        public void Standard() => Window(133, 12);
        public void Accelerate() { Standard(); Window(266, 6, 3); }
        public bool Active => Policy.Status.Contains("已生效");
        public bool Restored => !Policy.TryingHighRate && Events.Last() == "+normal" && Live == 1 && Peak == 1;
        public void Dispose() { Policy.Dispose(); lifetime.Dispose(); }
    }

    public static int Run()
    {
        int passed = 0;
        void Check(bool condition, string message) {
            if (!condition) throw new Exception("High rate: " + message);
            passed++;
        }
        foreach (var link in new[] { new Link(enabled: false), new Link(supported: false), new Link(interrupted: true) }) {
            using (link) {
                link.Standard(); link.Standard();
                Check(link.Reads == 0 && link.Events.SequenceEqual(["+normal"]), "standard path does no probing");
            }
            Check(link.Live == 0, "normal lease released");
        }
        using (var link = new Link()) {
            link.Standard();
            Check(link.Policy.TryingHighRate && !link.Active && link.Events.SequenceEqual(["+normal","-normal","+test"]),
                "measure the baseline and release its request before trying a new one");
            link.Window(266, 6);
            Check(!link.Active, "exclude negotiation window");
            link.Window(266, 6);
            Check(link.Active && link.Peak == 1, "real improvement and 7.5 ms readback qualify");
            link.Window(266, 6);
            Check(link.Reads == 2, "stable operation avoids repeated COM calls");
            link.Standard();
            Check(link.Active, "one weak sample is recoverable");
            link.Window(266, 6);
            link.Standard();
            Check(link.Active, "a good window clears a previous scheduling hiccup");
            link.Standard();
            Check(link.Restored, "sustained slowdown restores throughput preference");
            link.Standard(); link.Standard();
            Check(link.Events.SequenceEqual(["+normal","-normal","+test","-test","+normal"]) &&
                link.Logs.Any(line => line.Contains("回退后连接间隔")), "verify fallback once, no oscillation");
            link.Policy.Dispose(); link.Policy.Dispose();
            Check(link.Live == 0 && link.Events.Count == 6, "teardown is idempotent");
        }
        using (var link = new Link()) {
            link.Standard(); link.Window(133, 12, 3); link.Window(266, 6);
            Check(link.Active, "negotiation may take an extra measurement");
        }
        foreach (var (reports, units) in new (int,ushort)[] { (133,6), (266,12), (266,0), (266,4), (180,6) }) {
            using var link = new Link();
            link.Standard(); link.Window(reports, units, 3); link.Window(reports, units);
            Check(link.Restored, "confirmation needs both a valid faster interval and fresh high-rate input");
        }
        foreach (bool error in new[] { false, true }) {
            using var link = new Link { Throw = error, Reject = !error };
            link.Standard();
            Check(link.Restored && !link.Policy.SkipHighRateOnReconnect && link.Policy.Status.Contains("未接受"),
                "rejected and exceptional requests preserve play without marking a disconnect");
        }
        using (var link = new Link { DenyRead = true }) {
            link.Standard();
            Check(link.Events.Count == 1 && link.Policy.Status.Contains("无法读取"), "unreadable baseline stays unchanged");
        }
        using (var link = new Link { Reject = true, FailRestore = true }) {
            link.Standard();
            Check(link.Live == 0 && link.Policy.Status.Contains("系统默认"), "OS defaults when restore is unavailable");
        }
        using (var link = new Link { CancelOnRequest = true }) {
            link.Standard(); link.Standard();
            Check(link.Live == 0 && link.Events.Last() == "-test" && link.Policy.SkipHighRateOnReconnect,
                "cancellation drops a late successful request and suppresses the trial on automatic reconnect");
        }
        using (var link = new Link()) {
            link.Window(266, 6);
            Check(link.Events.Count == 1 && !link.Policy.TryingHighRate, "avoid renegotiating an already fast connection");
        }
        using (var link = new Link()) {
            link.Window(133, 12, silentMs: 280);
            Check(link.Events.Count == 1 && !link.Policy.TryingHighRate, "avoid probing an unstable baseline");
        }
        using (var link = new Link()) {
            link.Standard(); link.Window(266, 6, 3, 140); link.Window(266, 6, 2, 140);
            Check(link.Restored && link.Policy.Status.Contains("不稳定"), "recurring long gaps defeat a high average");
        }
        using (var link = new Link()) {
            link.Window(190, 12); link.Window(200, 8, 3); link.Window(200, 8);
            Check(link.Restored, "small gains alone do not justify changing an already fast link");
        }
        using (var link = new Link()) {
            link.Standard(); link.Window(227, 7, 3);
            Check(link.Active, "a clamped but substantially faster interval can still qualify");
        }
        using (var link = new Link()) {
            link.Accelerate();
            link.Window(266, 6, silentMs: 700);
            Check(link.Restored && link.Policy.SkipHighRateOnReconnect, "a burst after a long gap cannot mask the interruption");
        }
        foreach (bool confirmed in new[] { false, true }) {
            using var link = new Link();
            if (confirmed) link.Accelerate(); else link.Standard();
            link.Observe(.55);
            Check(link.Restored && link.Policy.SkipHighRateOnReconnect, "a high-rate stall survives immediate fallback");
            // The transport can remain nominally connected through the restore check.
            link.Window(0, 12);
            Check(link.Logs.Any(line => line.Contains("回退后连接间隔")), "normal lease verification completed before loss");
            bool interrupted = link.Policy.SkipHighRateOnReconnect;
            link.Policy.Dispose();
            using var reconnect = new Link(interrupted: interrupted);
            reconnect.Standard();
            Check(link.Live == 0 && reconnect.Events.SequenceEqual(["+normal"]) && reconnect.Reads == 0,
                "delayed disconnect after a trial or confirmed high-rate stall does not restart the experiment");
        }
        using (var link = new Link()) {
            link.Observe(.55);
            Check(!link.Policy.SkipHighRateOnReconnect, "a baseline stall cannot be attributed to high rate");
        }
        using (var link = new Link()) {
            link.Accelerate(); link.Observe(.55);
            Check(link.Restored, "ongoing stall triggers early fallback");
            Check(link.Policy.ReleaseForRecovery() && !link.Policy.ReleaseForRecovery(), "existing GATT recovery drops preference once");
            link.Standard();
            Check(link.Live == 0 && !link.Policy.Status.Contains("正在") && link.Policy.SkipHighRateOnReconnect,
                "GATT recovery cannot restart the experiment or forget the prior interruption");
        }
        using (var link = new Link()) {
            link.Accelerate();
            link.Policy.Dispose(); link.Standard();
            Check(link.Live == 0 && link.Events.Last() == "-test", "disconnect releases the trial without restoring on an expired link");
        }
        return passed;
    }
}
