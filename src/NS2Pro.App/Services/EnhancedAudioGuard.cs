using System.Diagnostics;
using NS2Pro.Core;

namespace NS2Pro.App.Services;

/// <summary>A short-lived owner around one virtual controller, including its teardown.</summary>
internal sealed class EnhancedAudioGuard : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource attached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task worker;
    private readonly Action<string> log;
    private readonly TaskCompletionSource<bool> identified = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile string message = "正在记住原音频设备…";
    private volatile string? warning;
    public string Message => message;
    public string? Warning => warning;
    public bool Ready => identified.Task.IsCompletedSuccessfully && identified.Task.Result && warning is null;
    private AudioEndpoint[] ownedEndpoints = [];
    private readonly HashSet<string> originalIds = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyList<AudioEndpoint> OwnedEndpoints => Volatile.Read(ref ownedEndpoints);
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

    internal void ControllerCreated() => attached.TrySetResult();

    public async Task WaitForProtectionAsync(CancellationToken token, TimeSpan? remaining = null)
    {
        // Audio failures never prevent a working controller connection.
        ControllerCreated();
        var limit = TimeSpan.FromSeconds(8);
        try { await identified.Task.WaitAsync(remaining is { } budget && budget < limit ? budget : limit, token); }
        catch (TimeoutException) { warning = "尚未确认音频设备，请在 Windows 声音设置中检查扬声器和麦克风。"; }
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
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            startup.CancelAfter(TimeSpan.FromSeconds(5));
            var before = await DualSenseDiscovery.CaptureAsync(startup.Token);
            initialized.TrySetResult();
            message = "已记住原音频设备，等待虚拟手柄…";
            await attached.Task.WaitAsync(stop.Token);
            Guid container = Guid.Empty;
            var clock = Stopwatch.StartNew();
            List<AudioEndpoint> endpoints = [];
            long lastCatalog = 0;
            while (!stop.IsCancellationRequested) {
                if (container == Guid.Empty) {
                    var candidate = await DualSenseDiscovery.FindNewAsync(before, stop.Token);
                    if (candidate != Guid.Empty) {
                        // USB and audio endpoints may appear in separate catalog updates. Require
                        // the same sole virtual controller after the audio device has appeared.
                        await Task.Delay(250, stop.Token);
                        endpoints = audio.Endpoints();
                        if (endpoints.Any(item => item.Container == candidate)) {
                            var confirmed = await DualSenseDiscovery.FindNewAsync(before, stop.Token);
                            container = AudioProtection.ConfirmContainer(candidate, confirmed);
                        }
                    }
                    if (container == Guid.Empty && clock.Elapsed.TotalSeconds > 15) throw new IOException("未能识别本次虚拟手柄的音频设备，请手动检查声音设置。");
                }
                if (container != Guid.Empty) {
                    if (lastCatalog == 0 || !Ready || Stopwatch.GetElapsedTime(lastCatalog).TotalSeconds >= 1) {
                        endpoints = audio.Endpoints(); lastCatalog = Stopwatch.GetTimestamp();
                    }
                    foreach (var endpoint in endpoints.Where(e => e.Container == container)) owned.Add(endpoint.Id);
                    Volatile.Write(ref ownedEndpoints, endpoints.Where(e => e.Container == container).ToArray());
                    if (owned.Count > 0) {
                        Restore(audio, policy, owned, endpoints);
                        message = "正在保持原来的声音与麦克风设备";
                        if (OwnedEndpoints.Select(e => e.Flow).Distinct().Count() == 2) {
                            warning = null; identified.TrySetResult(true);
                        }
                    } else if (clock.Elapsed.TotalSeconds > 15) throw new IOException("触觉音频端点尚未就绪，请手动检查声音设置。");
                }
                await Task.Delay(250, stop.Token);
            }
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) {
            warning = message = "音频自动保持暂不可用，请手动检查声音设置";
            initialized.TrySetException(error); identified.TrySetResult(false);
            try { log(message + "：" + error.Message); } catch (Exception) { }
        } finally {
            // The virtual output is disposed before this guard, but Windows may remove its
            // audio endpoints later. Only touch a default still pointing to our old endpoint.
            if (audio is not null) {
                try { if (policy is not null && owned.Count > 0) Restore(audio, policy, owned, audio.Endpoints()); }
                catch (Exception error) { try { log("音频收尾恢复未完成：" + error.Message); } catch (Exception) { } }
                audio.Dispose();
            }
            initialized.TrySetCanceled(); identified.TrySetResult(false);
        }
    }

    private void Restore(WindowsAudioDefaults audio, AudioDefaultPolicy policy, HashSet<string> owned, List<AudioEndpoint> endpoints)
    {
        var active = endpoints.Where(e => e.Active && (e.Container != Guid.Empty || originalIds.Contains(e.Id)))
            .Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var change in policy.Reconcile(audio.ReadDefaults(), owned, active))
            if (audio.Restore(change)) log($"已保持原音频设备 · {change.Slot.Flow}/{change.Slot.Role}");
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); await worker;
    }
}
