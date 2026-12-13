using System.Diagnostics;
using NS2Pro.Core;

namespace NS2Pro.App.Services;

/// <summary>A short-lived owner around one virtual controller, including its teardown.</summary>
internal sealed class EnhancedAudioGuard : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<long> attached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource outputSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task worker;
    private readonly Action<string> log;
    private volatile string? warning;
    private volatile bool outputStable;
    private volatile bool deadlineReached;
    private AudioEndpoint[] ownedEndpoints = [];
    private readonly HashSet<string> originalIds = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyList<AudioEndpoint> OwnedEndpoints => Volatile.Read(ref ownedEndpoints);
    internal ControllerIdentity[] Before { get; private set; } = [];
    public string? Warning => warning ?? (deadlineReached && !outputStable ?
        "电脑声音输出尚未稳定，请在 Windows 声音设置中确认输出设备。" : null);

    private sealed record RefreshRequest(CancellationToken Token)
    {
        internal TaskCompletionSource<bool> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private RefreshRequest? refresh;
    internal bool CanRefresh => outputStable && !worker.IsCompleted && !stop.IsCancellationRequested &&
        Volatile.Read(ref refresh) is null;

    internal async Task<bool> RefreshOutputAsync(CancellationToken token)
    {
        var request = new RefreshRequest(token);
        if (!CanRefresh || token.IsCancellationRequested ||
            Interlocked.CompareExchange(ref refresh, request, null) is not null) return false;
        // Run on the same worker as normal recovery so the two paths never fight each other.
        return await Task.WhenAny(request.Result.Task, worker) == request.Result.Task && await request.Result.Task;
    }

    public EnhancedAudioGuard(Action<string>? log = null)
    {
        this.log = log ?? (text => AppLog.Write("info", text));
        worker = Task.Run(RunAsync);
    }

    public static async Task<EnhancedAudioGuard?> StartAsync(CancellationToken token)
    {
        var guard = new EnhancedAudioGuard();
        string? issue;
        try { issue = await AudioProtection.StartupIssueAsync(guard.initialized.Task, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { await guard.DisposeAsync(); throw; }
        if (issue is null) return guard;
        AppLog.Write("warn", issue);
        await guard.DisposeAsync();
        token.ThrowIfCancellationRequested();
        return null;
    }

    internal void ControllerCreated() => attached.TrySetResult(Stopwatch.GetTimestamp());

    public async Task WaitForProtectionAsync(CancellationToken token, TimeSpan? remaining = null)
    {
        // Verification is bounded from bus attachment, including the feedback handshake.
        // A missing microphone must not hold up a working gamepad and playback device.
        ControllerCreated();
        var limit = TimeSpan.FromSeconds(5) - Stopwatch.GetElapsedTime(await attached.Task);
        if (remaining is { } budget && budget < limit) limit = budget;
        try { await outputSettled.Task.WaitAsync(limit > TimeSpan.Zero ? limit : TimeSpan.Zero, token); }
        catch (TimeoutException) { deadlineReached = true; log("声音输出仍在确认，将在连接后继续检查"); }
        token.ThrowIfCancellationRequested();
    }

    private async Task RunAsync()
    {
        WindowsAudioDefaults? audio = null;
        AudioDefaultPolicy? policy = null;
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try {
            audio = new();
            var defaults = audio.ReadDefaults();
            foreach (var id in defaults.Values.OfType<string>()) originalIds.Add(id);
            policy = new(defaults);
            using (var startup = CancellationTokenSource.CreateLinkedTokenSource(stop.Token)) {
                startup.CancelAfter(TimeSpan.FromSeconds(5));
                Before = await VirtualPadDiscovery.CaptureAsync(startup.Token);
            }
            initialized.TrySetResult();
            long start = await attached.Task.WaitAsync(stop.Token);
            var container = await FindContainerAsync(audio, start);
            List<AudioEndpoint> endpoints = [];
            long lastCatalog = 0;
            TimeSpan retryAt = TimeSpan.Zero;
            int failures = 0;
            while (!stop.IsCancellationRequested) {
                try {
                    var request = Volatile.Read(ref refresh);
                    if (lastCatalog == 0 || request is not null ||
                        Stopwatch.GetElapsedTime(lastCatalog).TotalMilliseconds >= (outputStable || deadlineReached ? 1000 : 200)) {
                        endpoints = audio.Endpoints();
                        lastCatalog = Stopwatch.GetTimestamp();
                        var own = endpoints.Where(e => e.Container == container).ToArray();
                        foreach (var endpoint in own) owned.Add(endpoint.Id);
                        Volatile.Write(ref ownedEndpoints, own);
                    }

                    var active = ActiveIds(endpoints);
                    var current = audio.ReadDefaults();
                    bool render = OwnedEndpoints.Any(e => e.Flow == AudioFlow.Render);
                    bool capture = OwnedEndpoints.Any(e => e.Flow == AudioFlow.Capture);
                    AudioRecovery Sample() => policy.Observe(current, owned, active, render, capture, Stopwatch.GetElapsedTime(start));
                    var state = Sample();
                    if (state.Changes.Count == 0) retryAt = TimeSpan.Zero;
                    else if (Stopwatch.GetElapsedTime(start) >= retryAt) {
                        var planned = state.Changes;
                        foreach (var change in planned) audio.TryChangeDefault(change);
                        // Re-read all roles: setting Console can also change Multimedia.
                        current = audio.ReadDefaults();
                        state = Sample();
                        if (retryAt == TimeSpan.Zero || state.Changes.Count == 0) {
                            int count = planned.Count(c => string.Equals(current[c.Slot], c.Target, StringComparison.OrdinalIgnoreCase));
                            log($"核对默认音频设备 · {count}/{planned.Count} 项已切回 · 距创建手柄 {Stopwatch.GetElapsedTime(start).TotalSeconds:F2} 秒");
                        }
                        // A driver may accept a write without applying it. Allow it to settle
                        // before retrying, while continuing to observe manual selections.
                        retryAt = state.Changes.Count == 0 ? TimeSpan.Zero :
                            Stopwatch.GetElapsedTime(start) + TimeSpan.FromMilliseconds(deadlineReached ? 1000 : 350);
                    }
                    failures = 0;
                    if (Stopwatch.GetElapsedTime(start).TotalSeconds >= 5) deadlineReached = true;
                    warning = deadlineReached && state.OutputStable && !state.CaptureConfirmed ?
                        "麦克风设备尚未确认，请在 Windows 声音设置中检查输入。" : null;
                    if (state.OutputStable != outputStable) {
                        outputStable = state.OutputStable;
                        log(outputStable ? $"已核对默认声音输出 · 连接后 {Stopwatch.GetElapsedTime(start).TotalSeconds:F2} 秒" :
                            "默认声音输出有变化，正在重新确认");
                        if (outputStable) outputSettled.TrySetResult();
                    }
                    if (request is not null) await RunRefreshAsync(request, audio, container);
                } catch (System.Runtime.InteropServices.COMException error) {
                    // MMDevice calls can fail mid-enumeration. A single failure shouldn't
                    // disable protection for the rest of the connection.
                    if (++failures >= 6) throw;
                    if (failures == 1) log($"音频设备正在变化，将重试 · 0x{error.HResult:X8}");
                }
                await Task.Delay(failures > 0 || outputStable || deadlineReached ? 250 : 100, stop.Token);
            }
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) {
            warning = "音频自动保持暂不可用，请在 Windows 声音设置中确认扬声器和麦克风。";
            initialized.TrySetException(error);
            try { log(warning + error.Message); } catch (Exception) { }
        } finally {
            // Don't wait for the startup window if the user cancels or a probe ends early.
            if (audio is not null) {
                try {
                    if (policy is not null && owned.Count > 0) {
                        var active = ActiveIds(audio.Endpoints());
                        foreach (var change in policy.Reconcile(audio.ReadDefaults(), owned, active))
                            audio.TryChangeDefault(change);
                    }
                } catch (Exception error) { try { log("音频收尾恢复未完成：" + error.Message); } catch (Exception) { } }
                audio.Dispose();
            }
            outputStable = false;
            initialized.TrySetCanceled();
            outputSettled.TrySetResult();
        }
    }

    private async Task<Guid> FindContainerAsync(WindowsAudioDefaults audio, long start)
    {
        while (Stopwatch.GetElapsedTime(start).TotalSeconds < 15) {
            var candidate = await VirtualPadDiscovery.FindNewAsync(Before, stop.Token);
            if (candidate != Guid.Empty) {
                // Require the same sole USBIP device across two scans, including one
                // after an audio endpoint in that container has appeared.
                await Task.Delay(250, stop.Token);
                if (audio.Endpoints().Any(item => item.Container == candidate))
                    return AudioProtection.ConfirmContainer(candidate, await VirtualPadDiscovery.FindNewAsync(Before, stop.Token));
            }
            await Task.Delay(100, stop.Token);
        }
        throw new IOException("未能识别本次虚拟手柄的音频设备。");
    }

    private HashSet<string> ActiveIds(List<AudioEndpoint> endpoints) =>
        endpoints.Where(e => e.Active && (e.Container != Guid.Empty || originalIds.Contains(e.Id)))
            .Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async Task RunRefreshAsync(RefreshRequest request, WindowsAudioDefaults audio, Guid container)
    {
        bool restored = false;
        try {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, request.Token);
            cancellation.CancelAfter(TimeSpan.FromSeconds(4));
            var token = cancellation.Token;
            var targets = OwnedEndpoints.Where(e => e.Flow == AudioFlow.Render && e.Active).ToArray();
            if (!outputStable || targets.Length != 1 || token.IsCancellationRequested ||
                await VirtualPadDiscovery.FindNewAsync(Before, token) != container) return;
            restored = await AudioOutputRefresh.RunAsync(targets[0].Id, audio.ReadDefaults, audio.TryChangeDefault, token);
            log(restored ? "已按用户请求重新切换并核对默认输出" : "未能确认手动重切结果，请检查 Windows 声音设置");
        } catch (OperationCanceledException) { }
        catch (Exception error) { log("重新切换声音输出未完成：" + error.Message); }
        finally {
            Interlocked.Exchange(ref refresh, null);
            request.Result.TrySetResult(restored);
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); await worker;
    }
}
