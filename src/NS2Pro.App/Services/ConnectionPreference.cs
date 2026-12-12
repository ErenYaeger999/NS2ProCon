using System.Diagnostics;
using NS2Pro.Core;

namespace NS2Pro.App.Services;

/// <summary>Owns one request at a time. Only the physical connection loop changes
/// preferences. The input callbacks and the UI never call into the Bluetooth stack.</summary>
internal sealed class ConnectionPreference : IDisposable
{
    private enum Phase { Standard, Baseline, Trial, High, VerifyRestore }
    private readonly Func<bool, IDisposable?> request;
    private readonly Func<ushort> readInterval;
    private readonly Action<string> log;
    private readonly CancellationToken token;
    private readonly Func<long> now;
    private IDisposable? lease;
    private Phase phase;
    private bool interruptedAtHighRate;
    private long nextCheck;
    private int consecutiveFailures;
    private ReportWindow baseline;
    private ushort baselineUnits;
    private volatile string status = "";
    internal string Status => status;
    internal bool TryingHighRate => phase is Phase.Trial or Phase.High;
    internal bool SkipHighRateOnReconnect => TryingHighRate || interruptedAtHighRate;

    internal ConnectionPreference(bool enabled, bool supported, bool interrupted, Func<bool, IDisposable?> request,
        Func<ushort> readInterval, CancellationToken token, Action<string> log, Func<long>? timestamp = null)
    {
        this.request = request;
        this.readInterval = readInterval;
        this.token = token;
        this.log = log;
        now = timestamp ?? Stopwatch.GetTimestamp;
        TryRequest(false);
        if (!enabled) return;
        if (!supported) status = "系统不支持，使用标准模式";
        else if (interrupted) status = "上次连接中断，本次使用标准模式";
        else {
            phase = Phase.Baseline;
            status = "正在测量标准回报率…";
        }
        log(status);
    }

    private bool TryRequest(bool fast)
    {
        if (token.IsCancellationRequested) return false;
        try { lease = request(fast); }
        catch (Exception error) { log($"申请{(fast ? "高速" : "标准")}参数失败 · {error.Message}"); }
        if (token.IsCancellationRequested) DropLease();
        return lease is not null;
    }

    private ushort Interval()
    {
        try {
            ushort units = readInterval();
            if (units is >= 6 and <= 3200) return units;
            log($"连接间隔无效 · {units}");
        } catch (Exception error) { log("读取连接间隔失败 · " + error.Message); }
        return 0;
    }

    // Called only after the primary report source has been selected. Every
    // measurement spans two full seconds with no startup or source-switch samples.
    internal void Observe(InputStreamSnapshot stream, InputPerformance performance)
    {
        if (phase == Phase.Standard || !stream.Open || token.IsCancellationRequested) return;
        long at = now();
        if (phase == Phase.VerifyRestore) {
            if (at < nextCheck) return;
            phase = Phase.Standard;
            ushort actual = Interval();
            log(actual == 0 ? "回退后未能确认连接间隔" : $"回退后连接间隔 {actual * 1.25:F2} ms");
            return;
        }
        if (stream.Reports == 0) return;
        if (stream.LastInputAgeSeconds >= .5) {
            FallbackForInterruption();
            return;
        }
        if (nextCheck == 0) { nextCheck = at + 2 * Stopwatch.Frequency; return; }
        if (at < nextCheck) return;
        nextCheck = at + 2 * Stopwatch.Frequency;
        var sample = performance.MeasureTwoSeconds(at);
        if (phase == Phase.Baseline) {
            baseline = sample;
            baselineUnits = Interval();
            LogSample("标准", baselineUnits, sample);
            if (baselineUnits == 0) { Fallback("无法读取连接间隔"); return; }
            if (sample.Hertz < 30 || sample.LongestGapMilliseconds > 200) { Fallback("当前输入不稳定"); return; }
            if (sample.Hertz >= 120 || baselineUnits == 6) {
                status = sample.Hertz >= 120 ? "当前回报率已较高，保留原连接" : "连接间隔已是 7.5 ms，保留原连接";
                phase = Phase.Standard;
                log(status);
                return;
            }
            DropLease();
            phase = Phase.Trial;
            if (!TryRequest(true)) {
                // A lost link may cancel synchronously during negotiation. Leave
                // the trial marked so automatic reconnect uses the safe profile.
                if (!token.IsCancellationRequested) Fallback("系统未接受请求");
                return;
            }
            // Request success is only acknowledgement. Give the link time to
            // renegotiate before collecting fresh samples.
            nextCheck = now() + 3 * Stopwatch.Frequency;
            status = "正在验证高回报率…";
            log("已申请 7.5 ms，等待实际输入验证");
            return;
        }

        if (sample.LongestGapMilliseconds >= 500) { FallbackForInterruption(); return; }
        bool improved = sample.Hertz >= Math.Max(95, baseline.Hertz * 1.2);
        bool stable = sample.P95Milliseconds <= Math.Max(20, baseline.P95Milliseconds * 1.25) &&
                      sample.LongestGapMilliseconds <= Math.Max(100, baseline.LongestGapMilliseconds * 2);
        // Keep monitoring the real reports without polling WinRT during play.
        if (phase == Phase.High && improved && stable) { consecutiveFailures = 0; return; }
        ushort interval = Interval();
        LogSample(phase == Phase.High ? "复测" : "试用", interval, sample);
        if (phase == Phase.Trial && interval is >= 6 and < 12 && interval < baselineUnits && improved && stable) {
            phase = Phase.High;
            consecutiveFailures = 0;
            status = $"高回报率已生效 · {interval * 1.25:0.##} ms";
            log(status);
            return;
        }
        // Allow a second independent window for a slow negotiation or a single
        // scheduling hiccup. Never cycle between profiles in the same connection.
        if (++consecutiveFailures < 2) return;
        Fallback(!stable ? "输入不稳定" : !improved ? "回报率提升不足" :
            interval == 0 ? "无法确认连接间隔" : "连接间隔未缩短");
    }

    private void LogSample(string label, ushort units, ReportWindow sample)
    {
        string interval = units == 0 ? "未知" : $"{units * 1.25:F2} ms";
        log($"{label} · 间隔 {interval} · 有效输入 {sample.Hertz:F1} Hz · P95 {sample.P95Milliseconds:F1} ms · 最大间隙 {sample.LongestGapMilliseconds:F1} ms");
    }

    private void FallbackForInterruption()
    {
        // Windows may report link loss only after the BLE supervision timeout,
        // when the 500 ms input watchdog has already restored the normal lease.
        interruptedAtHighRate |= TryingHighRate;
        Fallback("输入中断");
    }

    private void Fallback(string reason)
    {
        bool restore = TryingHighRate;
        phase = Phase.Standard;
        if (restore) {
            DropLease();
            TryRequest(false);
            if (token.IsCancellationRequested) return;
            phase = Phase.VerifyRestore;
            nextCheck = now() + 2 * Stopwatch.Frequency;
        }
        status = reason + (lease is null ? "，使用系统默认参数" : restore ? "，已回退到标准模式" : "，使用标准模式");
        log(status);
    }

    private bool DropLease()
    {
        if (lease is not { } value) return false;
        lease = null;
        try { value.Dispose(); } catch (Exception error) { log("释放连接参数失败 · " + error.Message); }
        return true;
    }

    internal bool ReleaseForRecovery()
    {
        phase = Phase.Standard;
        if (status.Length > 0) status = "输入曾中断，本次使用系统默认参数";
        return DropLease();
    }

    public void Dispose() { phase = Phase.Standard; DropLease(); }
}
