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

    private sealed class ProbePad : IGameOutput
    {
        public bool FeedbackAvailable { get; set; } = true;
        public int Resets, Updates, Disposals;
        public event Action<byte, byte>? RumbleChanged { add { } remove { } }
        public event Action<long>? InputForwarded { add { } remove { } }
        public void Update(XboxReport report, long receivedAt = 0) { Updates++; }
        public void UpdateMotion(MotionState? state) { }
        public void Reset() { Resets++; }
        public void Dispose() { Disposals++; }
    }

    private static async Task CheckVerifiedOutputAsync()
    {
        const GameOutputMode enhanced = GameOutputMode.DualSenseExperimental;
        var selfTests = new List<int>();
        await using var preparation = new EnhancementService((port, _) => { selfTests.Add(port); return Task.CompletedTask; });
        int managed = EnhancementComponents.ApiPort, external = 3242;
        foreach (var port in new[] { managed, external }) {
            var checks = new ConnectionChecks(_ => Task.CompletedTask,
                ct => preparation.CompletePreparationAsync(port, false, false, ct),
                _ => throw new Exception("Preflight must not require ViGEmBus"));
            if (await checks.SelectAsync(enhanced, default) != enhanced || !preparation.Status.Ready || selfTests.Count != 0)
                throw new Exception("An automatic check added a temporary USB device");
        }
        await preparation.CompletePreparationAsync(external, false, true, default);
        await preparation.CompletePreparationAsync(managed, true, false, default);
        if (!selfTests.SequenceEqual(new[] { external, managed })) throw new Exception("Explicit self-test skipped or repeated");
        Passed.Add("Managed and external preflight leave audio devices alone, explicit checks and installation still self-test");

        int opens = 0, drivers = 0, common = 0;
        var pad = new ProbePad();
        Task<EnvironmentItem> CheckDriver(CancellationToken _) {
            drivers++;
            if (pad.Disposals != 1) throw new Exception("Enhanced output still attached while preparing Xbox");
            return Task.FromResult(new EnvironmentItem("ViGEmBus", true, "Ready"));
        }
        Func<Task> audio = () => Task.CompletedTask;
        var factory = new GameOutputFactory(() => { common++; return new ProbePad(); }, ct => {
            opens++;
            return HapticEnvironmentProbe.ValidateAttachedAsync(new(enhanced, pad), () => Task.FromResult(true), audio, ct, ct);
        });
        await using (var session = await factory.OpenAsync(enhanced, CheckDriver, default)) {
            session.Output.Update(default);
            if (session.Mode != enhanced || opens != 1 || pad.Resets != 1 || pad.Updates != 1 || pad.Disposals != 0)
                throw new Exception("Verified device was detached or replaced before input forwarding");
            pad.FeedbackAvailable = false;
        }
        if (pad.Disposals != 1 || common != 0 || drivers != 0) throw new Exception("Unexpected mid-session fallback");
        Passed.Add("The verified device forwards input and is removed exactly once on disconnect");

        pad = new ProbePad();
        audio = () => { pad.FeedbackAvailable = false; return Task.CompletedTask; };
        await using (var fallback = await factory.OpenAsync(enhanced, CheckDriver, default)) {
            if (fallback.Mode != GameOutputMode.Xbox || drivers != 1 || common != 1 || pad.Disposals != 1)
                throw new Exception("Failed feedback check did not release the output before a checked Xbox fallback");
        }
        pad = new ProbePad();
        try {
            await using var unexpected = await factory.OpenAsync(enhanced,
                _ => Task.FromResult(new EnvironmentItem("ViGEmBus", false, "Missing", ConnectionRemedy.Driver)), default);
            throw new Exception("Opened Xbox without its driver");
        } catch (ConnectionFailure failure) when (failure.Remedy == ConnectionRemedy.Driver) { }
        if (pad.Disposals != 1 || common != 1) throw new Exception("Dual failure leaked a controller");
        Passed.Add("Feedback loss during validation releases the device, checks Xbox once and preserves missing-driver recovery");

        pad = new ProbePad();
        using var stop = new CancellationTokenSource();
        audio = () => { stop.Cancel(); return Task.CompletedTask; };
        try {
            await using var unexpected = await factory.OpenAsync(enhanced, CheckDriver, stop.Token);
            throw new Exception("Cancelled validation opened an output");
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        if (pad.Disposals != 1 || common != 1 || drivers != 1) throw new Exception("Cancellation leaked a pad or checked Xbox");
        Passed.Add("Cancellation during audio stabilization detaches the controller without trying Xbox");

        using var budget = new CancellationTokenSource();
        pad = new ProbePad();
        await using (var verified = await HapticEnvironmentProbe.ValidateAttachedAsync(new(enhanced, pad),
            () => Task.FromResult(true), () => { budget.Cancel(); return Task.CompletedTask; }, budget.Token, default)) {
            if (verified.Output != pad || pad.Disposals != 0) throw new Exception("An optional audio timeout invalidated a verified renderer");
        }
        pad = new ProbePad();
        using var interrupted = new CancellationTokenSource();
        audio = () => { pad.FeedbackAvailable = false; return Task.CompletedTask; };
        try {
            await using var unexpected = await factory.OpenAsync(enhanced, ct => {
                interrupted.Cancel();
                return Task.FromResult(new EnvironmentItem("ViGEmBus", true, "Ready"));
            }, interrupted.Token);
            throw new Exception("Cancellation during driver validation still created Xbox");
        } catch (OperationCanceledException) when (interrupted.IsCancellationRequested) { }
        if (pad.Disposals != 1 || common != 1) throw new Exception("Cancellation crossed the fallback boundary");
        Passed.Add("A spent optional audio budget keeps verified output, cancellation during fallback never opens Xbox");
    }

    private static async Task CheckConnectionWorkflowAsync(MainWindow window, ControllerService service,
        AppSettings settings, ConnectionGuideView guide)
    {
        await CheckVerifiedOutputAsync();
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
                try { await using var output = await factory.CreateAsync(mode, default); throw new Exception("Expected output failure"); }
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
            if (page == "test") {
                // Exercise the tab control and reset keyboard focus before capturing the live state.
                var inputTab = Descendants(root).OfType<RadioButton>().Single(r => Equals(r.Content, "按键与摇杆"));
                inputTab.Focus(FocusState.Pointer);
            }
        }
        foreach (var (width,height) in new[] { (1200,870), (850,650), (600,650) }) {
            var scale = root.XamlRoot.RasterizationScale;
            window.AppWindow.Resize(new((int)(width*scale), (int)(height*scale)));
            await Task.Delay(250);
            Set(new(ConnectionPhase.Idle,""));
            await CheckRearMappingAsync(window, settings, Set, width);
            if (width == 600) {
                foreach (var page in new[] { "mapping", "settings" }) {
                    Navigate(window, page); await Task.Delay(180); await Capture(root, $"{page}-{width}.png");
                }
            }
            Navigate(window, "setup");
            await Inspect("setup", width, Field<Button>(guide,"start"));
            window.GetType().GetMethod("OpenTest", Private)!.Invoke(window, [Type.Missing]);
            var testLive = Field<object>(window, "live");
            var testAction = Field<Button>(testLive, "connectButton");
            await Inspect("test", width, testAction);
            Set(new(ConnectionPhase.Connected, "已连接", "02:00:00:00:12:34", 66.7, 133) { Output = GameOutputMode.Xbox },
                new(new XboxReport { Buttons = 0x1000, LeftX = -19660, LeftY = 13107, RightX = 9830, RightY = -13107 },
                    new(-.60, .40), new(.30, -.40), new(-.62, .41), new(.32, -.42), 2, 0, 0, 80));
            scroll.ChangeView(null, 0, null, true);
            await Inspect("test-connected", width, testAction);
            if (!Equals(testAction.Content, "断开 PC 连接") || scroll.VerticalOffset > 1)
                throw new Exception($"Test {width} disconnect action is not accessible on the first screen");
            var model = Field<ControllerFaceView>(testLive, "Model");
            var origin = model.TransformToVisual(scroll).TransformPoint(default);
            double contentWidth = scroll.ActualWidth - scroll.Padding.Left - scroll.Padding.Right;
            if (model.Visibility != Visibility.Visible || model.ActualHeight < (width == 1200 ? 400 : 280) ||
                model.ActualWidth <= 0 || origin.X < scroll.Padding.Left - 1 ||
                origin.X + model.ActualWidth > scroll.Padding.Left + contentWidth + 1 ||
                origin.Y < -1 || origin.Y + model.ActualHeight > scroll.ViewportHeight + 1)
                throw new Exception($"Test {width} controller at {origin.X},{origin.Y} measures {model.ActualWidth} x {model.ActualHeight} in {contentWidth} x {scroll.ViewportHeight}");
            var readout = Field<object>(window, "testReadout");
            string Reading(string name) => Field<TextBlock>(readout, name).Text;
            if (Reading("physical") != "A" || Reading("logical") != "A" || Reading("output") != "A")
                throw new Exception("The live Xbox preview does not show A");
            settings.Layout = ButtonLayout.Positions;
            Set(new(ConnectionPhase.Connected, "已连接", Hertz: 65.6, Reports: 4705) { Output = GameOutputMode.DualSenseExperimental },
                new(new XboxReport { Buttons = 0x2000, LeftTrigger = 255 }, default, default, default, default, 2, 32, 0, 80));
            root.UpdateLayout();
            if (Reading("physical") != "A + ZL" || Reading("logical") != "B + LT" || Reading("output") != "○ + L2" ||
                Math.Abs(model.TransformToVisual(scroll).TransformPoint(default).Y - origin.Y) > 1)
                throw new Exception("DualSense combination or preview alignment regressed");
            if (width == 1200 && Environment.GetCommandLineArgs().Contains("--capture-layout"))
                await Capture(root, $"test-dualsense-{width}.png");
            Set(new(ConnectionPhase.WaitingForInput,"等待输入") { Output = GameOutputMode.DualSenseExperimental });
            if (Reading("physical") != "—" || Reading("output") != "—" || Reading("rate") != "—")
                throw new Exception("Test retains stale input or cadence after an interruption");
            settings.Layout = ButtonLayout.Labels;
            if (width == 1200) {
                var sections = Descendants(root).OfType<RadioButton>().Where(r => r.GroupName == "ControllerTest")
                    .ToDictionary(r => (string)r.Content);
                foreach (var (label, expected) in new[] { ("震动", "Rumble"), ("六轴", "Motion"), ("按键与摇杆", "Input") }) {
                    sections[label].IsChecked = true;
                    root.UpdateLayout();
                    if (Field<object>(window, "activeTest").ToString() != expected ||
                        sections.Values.Count(tab => tab.IsChecked == true) != 1)
                        throw new Exception("Failed to select " + label);
                }
                Passed.Add("Test segments switch between live keys, haptics and motion without leaving the page");
            }
            Passed.Add($"Test {width} renders mapped DualSense combinations and clears stale values on interruption");
            Passed.Add($"Connected test {width} x {height}: controller size and position, first-screen disconnect and keyboard focus");
            Set(new(ConnectionPhase.Idle, ""));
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
            Set(new(ConnectionPhase.Connected, "已连接", "02:00:00:00:12:34", 66.7, 133) { Output = GameOutputMode.Xbox },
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
