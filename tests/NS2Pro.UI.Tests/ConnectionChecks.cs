using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NS2Pro.App;
using NS2Pro.App.Controls;
using NS2Pro.App.Services;
using NS2Pro.Core;
using System.Diagnostics;

internal static partial class Program
{
    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, Private | System.Reflection.BindingFlags.Public)!.GetValue(owner)!;

    private static void Navigate(MainWindow window, string page) =>
        window.GetType().GetMethod("SelectPage", Private)!.Invoke(window, [page]);

    private static async Task CheckConnectionWorkflowAsync(MainWindow window, ControllerService service,
        AppSettings settings, ConnectionGuideView guide)
    {
        Navigate(window, "overview");
        var manager = Field<EnhancementService>(window, "enhancement");
        var status = manager.GetType().GetField("status", Private)!;
        var notice = Field<TextBlock>(window, "enhancementMessage");
        void Refresh() => window.GetType().GetMethod("UpdateEnhancementUi", Private)!.Invoke(window, null);
        async Task Start(ConnectionPhase expected)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Observe(ConnectionInfo info) {
                if (info.Phase == expected || info.Phase == ConnectionPhase.Error) completion.TrySetResult();
            }
            service.Changed += Observe;
            try {
                await (Task)window.GetType().GetMethod("BeginConnectionAsync", Private)!.Invoke(window, null)!;
                await completion.Task.WaitAsync(TimeSpan.FromSeconds(4));
                if (service.Info.Phase != expected) throw new Exception($"Expected {expected}, got {service.Info}");
            } finally { service.Changed -= Observe; }
        }
        var ok = new EnvironmentItem("Windows", true, "Windows 就绪");
        var ready = new EnvironmentItem("蓝牙", true, "蓝牙就绪");
        var missing = new EnvironmentItem("通用驱动", false, "缺少 ViGEmBus", ConnectionRemedy.Driver);
        guide.CheckEnvironment = () => Task.FromResult(new EnvironmentReport(ok, ready, missing));
        try {
            var factory = new GameOutputFactory(() => throw new MissingDriverException(), _ => throw new OperationCanceledException());
            foreach (var mode in Enum.GetValues<GameOutputMode>()) {
                try { using var output = await factory.CreateAsync(mode, default); throw new Exception("Expected output failure"); }
                catch (ConnectionFailure failure) when (failure.Remedy == (mode == GameOutputMode.Xbox ? ConnectionRemedy.Driver : ConnectionRemedy.Enhancement)
                    && !failure.Message.Contains("蓝牙")) { }
            }
            Passed.Add("An output failing after device discovery offers driver or enhancement recovery, not a Bluetooth timeout");
            settings.PreferNativeHaptics = true;
            status.SetValue(manager, new EnhancementStatus(EnhancementPhase.Ready, "组件已就绪"));
            int commonCalls = 0;
            service.PreviewChecks = new(_ => Task.CompletedTask, _ => Task.FromResult(true),
                _ => { commonCalls++; return Task.FromResult(missing); });
            await Start(ConnectionPhase.Searching);
            Refresh();
            if (commonCalls != 0 || !service.Presentation.Enhanced || notice.Text.Contains("已连接"))
                throw new Exception("Ready enhancement requires ViGEmBus or calls searching connected");
            foreach (var phase in new[] { ConnectionPhase.Connected, ConnectionPhase.WaitingForInput, ConnectionPhase.Stopping }) {
                service.GetType().GetField("info", Private)!.SetValue(service, service.Info with { Phase = phase });
                Refresh();
                if (notice.Text.Contains("已连接") != (phase == ConnectionPhase.Connected)) throw new Exception("Stale phase " + phase);
            }
            await service.StopAsync();
            await guide.RefreshEnvironmentAsync();
            if (!Field<Button>(guide, "start").IsEnabled) throw new Exception("Guide blocks ready enhancement without common driver");
            settings.PreferNativeHaptics = false; guide.Update();
            if (Field<Button>(guide, "start").IsEnabled) throw new Exception("Guide cached previous game mode");
            Passed.Add("Ready enhancement searches without ViGEmBus, mode changes refresh the guide and only connected means ready");
            settings.PreferNativeHaptics = true;
            status.SetValue(manager, new EnhancementStatus(EnhancementPhase.Error, "增强不可用"));
            service.PreviewChecks = new(_ => Task.CompletedTask, _ => Task.FromResult(false),
                _ => Task.FromResult(new EnvironmentItem("通用驱动", true, "通用驱动就绪")));
            await Start(ConnectionPhase.Searching);
            if (!service.Presentation.Fallback || !settings.PreferNativeHaptics || Field<string>(window, "selectedPage") != "overview")
                throw new Exception("Failed enhancement blocks search or loses preference");
            Passed.Add("Failed enhancement reaches the actual Xbox search state without overwriting the preference");
            await service.StopAsync();
            service.PreviewChecks = service.PreviewChecks with { Common = _ => Task.FromResult(missing) };
            await Start(ConnectionPhase.Error);
            guide.Update();
            if (service.Info.Remedy != ConnectionRemedy.Driver || Field<Button>(guide,"driver").Visibility != Visibility.Visible ||
                Field<Button>(guide,"repair").Visibility != Visibility.Visible || Field<Button>(guide,"start").IsEnabled)
                throw new Exception("Missing driver recovery loop");
            Passed.Add("Dual failure exposes driver and enhancement repair, independently of the selected mode");
            await service.StopAsync();
            service.PreviewChecks = service.PreviewChecks with {
                Platform = _ => throw new ConnectionFailure("蓝牙已关闭", ConnectionRemedy.Bluetooth) };
            await Start(ConnectionPhase.Error);
            if (service.Info.ActionText != "打开蓝牙设置") throw new Exception("Wrong Bluetooth recovery action");
            await service.StopAsync();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.PreviewChecks = new(_ => Task.CompletedTask, async ct => {
                started.SetResult(); await Task.Delay(Timeout.Infinite, ct); return false;
            }, _ => { commonCalls++; return Task.FromResult(missing); });
            await service.StartAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(4));
            if (service.Info.Phase != ConnectionPhase.Idle || commonCalls != 0) throw new Exception("Cancelled connection fell back");
            Passed.Add("Bluetooth failure offers Windows settings and cancelled preparation never falls back");
        } finally {
            await service.StopAsync(); service.PreviewChecks = null;
            settings.PreferNativeHaptics = false;
            status.SetValue(manager, new EnhancementStatus(EnhancementPhase.Unchecked, "等待检测"));
        }
    }

    private static async Task CheckWindowsAsync(MainWindow window, ControllerService controller, AppSettings settings,
        ConnectionGuideView guide)
    {
        var root = (FrameworkElement)window.Content;
        var scroll = Field<ScrollViewer>(window, "pageScroll");
        var ok = new EnvironmentItem("Windows", true, "已就绪");
        guide.CheckEnvironment = () => Task.FromResult(new EnvironmentReport(ok,
            new("蓝牙", true, "已就绪"), new("通用驱动", true, "已就绪")));
        settings.Layout = ButtonLayout.Labels;
        settings.PreferNativeHaptics = false;
        var original = window.AppWindow.Size;
        void Set(ConnectionInfo info, ControllerInput? input = null)
        {
            controller.GetType().GetField("info", Private)!.SetValue(controller, info);
            controller.GetType().GetField("input", Private)!.SetValue(controller, input);
            window.GetType().GetMethod("UpdateStatus", Private)!.Invoke(window, [info]);
            window.GetType().GetMethod("UpdateLiveInput", Private)!.Invoke(window, null);
        }
        async Task Inspect(string page, int width, Button action, bool enabled = true)
        {
            await Task.Delay(120); root.UpdateLayout();
            var at = action.TransformToVisual(scroll).TransformPoint(default);
            double bottom = at.Y + action.ActualHeight;
            if (action.ActualHeight < 25 || action.Visibility != Visibility.Visible || !action.IsTabStop ||
                enabled && !action.IsEnabled || at.Y < -1 || at.X < -1 || bottom > scroll.ViewportHeight + 1 ||
                at.X + action.ActualWidth > scroll.ActualWidth + 1)
                throw new Exception($"{page} {width} CTA at {at.X},{at.Y} bottom {bottom} exceeds {scroll.ViewportHeight} or cannot be focused");
            if (page is "connected" or "overview" or "driver" &&
                Field<NS2Pro.App.Controls.ControllerFaceView>(Field<object>(window,"live"), "Model").Visibility != Visibility.Visible)
                throw new Exception($"Controller illustration collapsed at {width}");
            if (Environment.GetCommandLineArgs().Contains("--capture-layout")) await Capture(root, $"{page}-{width}.png");
            if (enabled && !action.Focus(FocusState.Keyboard)) throw new Exception($"{page} {width} CTA rejects keyboard focus");
        }
        foreach (var (width,height) in new[] { (1200,870), (850,650), (600,650) }) {
            var scale = root.XamlRoot.RasterizationScale;
            window.AppWindow.Resize(new((int)(width*scale), (int)(height*scale)));
            await Task.Delay(250);
            Set(new(ConnectionPhase.Idle,""));
            if (width == 600) {
                foreach (var page in new[] { "mapping", "settings" }) {
                    Navigate(window, page); await Task.Delay(180); await Capture(root, $"{page}-{width}.png");
                }
            }
            Navigate(window, "setup");
            await Inspect("setup", width, Field<Button>(guide,"start"));
            Navigate(window, "test");
            await Inspect("test", width, Field<Button>(Field<object>(window,"live"),"connectButton"));
            Navigate(window, "overview");
            var live = Field<object>(window,"live");
            var connect = Field<Button>(live,"connectButton");
            await Inspect("overview", width, connect);
            Set(new(ConnectionPhase.Searching, "长按手柄顶部 SYNC，直到指示灯循环闪烁") { Output = GameOutputMode.Xbox });
            await Inspect("search", width, connect);
            settings.PreferNativeHaptics = true;
            Set(new(ConnectionPhase.Error, "未找到 ViGEmBus 驱动", Remedy: ConnectionRemedy.Driver));
            if (!Equals(connect.Content,"安装通用驱动")) throw new Exception("Missing driver does not offer installation");
            await Inspect("driver", width, connect);
            settings.PreferNativeHaptics = false;
            Field<InputPerformance>(controller, "performance").RecordForward(Stopwatch.GetTimestamp() - Stopwatch.Frequency / 2000);
            Set(new(ConnectionPhase.Connected, "已连接", "02:00:00:00:12:34", 125, 250) { Output = GameOutputMode.Xbox },
                new(new XboxReport { Buttons = 0x1000 }, default, default, default, default, 2, 0, 0, 80));
            if (Field<TextBlock>(live,"addressText").Text.Contains("02:00:00")) throw new Exception("Full address is exposed");
            await Inspect("connected", width, Field<Button>(live, "openTest"));
            Set(new(ConnectionPhase.WaitingForInput, "输入中断，正在尝试恢复") { Output = GameOutputMode.Xbox });
            await Inspect("interrupted", width, connect);
            Passed.Add($"Real {width} x {height} window with update available: guide, test, overview, search, repair, connected and paused CTAs visible and focusable");
        }
        Set(new(ConnectionPhase.Idle,"")); window.AppWindow.Resize(original);
        var timer = Field<DispatcherTimer>(window, "timer");
        if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) {
            presenter.Minimize();
            await Task.Delay(500);
            if (timer.IsEnabled) throw new Exception("Minimized window keeps rendering");
            presenter.Restore(); await Task.Delay(500);
            if (!timer.IsEnabled) throw new Exception("Restored window cannot render");
            Passed.Add("Minimizing pauses live UI refresh and restoring resumes it");
        }
    }
}
