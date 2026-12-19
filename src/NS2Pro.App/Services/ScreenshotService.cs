using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace NS2Pro.App.Services;

internal sealed record ScreenshotResult(bool Saved, string Message, bool Test = false);

/// <summary>Only the button edge snapshots the target. Never follow focus to a different window on failure.</summary>
internal sealed class ScreenshotService(Action<ScreenshotResult> report) : IDisposable
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool MessageBeep(uint type);

    private readonly record struct Request(ScreenshotOptions Options, nint Window, uint Process, uint Thread,
        nint Monitor, DateTime Pressed, long Timestamp, bool Test);
    private readonly Channel<Request> queue = Channel.CreateBounded<Request>(new BoundedChannelOptions(2) {
        SingleReader = true, AllowSynchronousContinuations = false, FullMode = BoundedChannelFullMode.Wait
    });
    private readonly CancellationTokenSource stop = new();
    private int disposed;
    public void Start(bool prepare) => _ = Task.Run(() => RunAsync(prepare));

    // Called from the BLE input pump. Do no disk, graphics, UI, or window-message work here.
    public void RequestShot(ScreenshotOptions options, nint testWindow = 0)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        bool test = testWindow != 0;
        nint window = test ? testWindow : GetForegroundWindow();
        uint tid = NativeMethods.GetWindowThreadProcessId(window, out uint pid);
        nint monitor = !test && options.WholeMonitor ? MonitorFromWindow(window, 0) : 0;
        if (!queue.Writer.TryWrite(new(options, window, pid, tid, monitor, DateTime.Now, Stopwatch.GetTimestamp(), test)))
            report(new(false, "上一次截图还在保存，请稍后再试。", test));
    }

    private async Task RunAsync(bool prepare)
    {
        var token = stop.Token;
        try {
            using var capture = new WindowsFrameCapture();
            if (prepare) {
                try { capture.Prepare(); }
                catch (Exception error) { AppLog.Write("warn", $"截图设备待重试 (0x{error.HResult:X8})"); }
            }
            await foreach (var req in queue.Reader.ReadAllAsync(token)) {
                if (token.IsCancellationRequested) break;
                try {
                    bool display = !req.Test && req.Options.WholeMonitor;
                    if (req.Window == 0 || req.Thread == 0 ||
                        NativeMethods.GetWindowThreadProcessId(req.Window, out var pid) != req.Thread || pid != req.Process ||
                        (!req.Test && GetForegroundWindow() != req.Window) ||
                        (display && (req.Monitor == 0 || MonitorFromWindow(req.Window, 0) != req.Monitor)) ||
                        Stopwatch.GetElapsedTime(req.Timestamp).TotalSeconds > 1) {
                        report(new(false, "当前窗口已变化或不可用，请回到游戏后重试。", req.Test));
                        continue;
                    }
                    using var png = new MemoryStream();
                    await capture.SavePngAsync(display ? req.Monitor : req.Window, display, png, token);
                    string file = await ScreenshotStorage.SaveAsync(req.Options.Folder, png, req.Pressed, token);
                    if (req.Options.Sound) MessageBeep(0);
                    report(new(true, "已保存 " + file, req.Test));
                } catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception error) {
                    AppLog.Write("warn", $"截图未保存 · {error.GetType().Name} (0x{error.HResult:X8})");
                    report(new(false, Failure(error), req.Test));
                }
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { stop.Dispose(); }
    }

    internal static string Failure(Exception error) => error switch {
        DirectoryNotFoundException => "找不到保存文件夹，请重新选择。",
        UnauthorizedAccessException => "没有访问权限，请检查截图权限或更换可写的文件夹。",
        IOException => "无法保存 PNG，请检查文件夹写入权限和剩余空间。",
        TimeoutException or OperationCanceledException => "未及时收到画面，请回到游戏窗口后重试。",
        InvalidOperationException or NotSupportedException => error.Message,
        _ => "无法截取此窗口，请确认窗口可见，或在截图设置中选择所在显示器。"
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        queue.Writer.TryComplete();
    }
}
