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

        const GameOutputMode nintendo = GameOutputMode.Switch2Pro;
        var nsChecks = new ConnectionChecks(_ => Task.CompletedTask,
            ct => preparation.CompletePreparationAsync(managed, false, false, ct, nintendo),
            _ => throw new Exception("Nintendo must not require Xbox drivers"));
        if (await nsChecks.SelectAsync(nintendo, default) != nintendo ||
            !preparation.Status.Message.Contains("Switch 2 Pro") || selfTests.Count != 2)
            throw new Exception("Switch 2 Pro prepared the wrong persona or audio");
        try {
            await (nsChecks with { Enhanced = _ => Task.FromResult(false) }).SelectAsync(nintendo, default);
            throw new Exception("Nintendo preference silently fell back");
        } catch (ConnectionFailure e) when (e.Remedy == ConnectionRemedy.Enhancement) { }
        var nsFactory = new GameOutputFactory(() => throw new Exception("Unexpected Xbox creation"),
            _ => throw new IOException("ns2pro not available"));
        try {
            await nsFactory.OpenAsync(nintendo, _ => throw new Exception("Unexpected Xbox recovery"), default);
            throw new Exception("Nintendo attach failure was ignored");
        } catch (ConnectionFailure e) when (e.Remedy == ConnectionRemedy.Enhancement && e.Message.Contains("ns2pro")) { }
        Passed.Add("Nintendo never probes DualSense audio or silently falls back to Xbox");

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

    private static async Task CheckOutputGuideAsync(MainWindow window, ControllerService service, AppSettings settings,
        ConnectionGuideView guide, EnhancementService manager)
    {
        var status = manager.GetType().GetField("status", Private)!;
        var pending = new TaskCompletionSource<EnvironmentReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var modes = new List<GameOutputMode>();
        var system = new EnvironmentItem("Windows", true, "已就绪");
        var bluetooth = new EnvironmentItem("蓝牙", true, "已就绪");
        var xbox = new EnvironmentItem("Xbox 驱动", false, "缺少 ViGEmBus", ConnectionRemedy.Driver);
        var xboxReport = new EnvironmentReport(system, bluetooth, xbox);
        settings.RequestedOutput = GameOutputMode.Xbox;
        guide.CheckEnvironment = mode => {
            modes.Add(mode);
            return mode == GameOutputMode.Xbox ? pending.Task : Task.FromResult(new EnvironmentReport(system, bluetooth, null));
        };
        Navigate(window, "setup");
        var scan = guide.RefreshEnvironmentAsync();
        if (scan.IsCompleted || Field<Button>(guide, "start").IsEnabled) throw new Exception("Unexpected guide check state");
        window.Content.UpdateLayout();
        await InvokeAsync(Field<HyperlinkButton>(guide, "chooseOutput"));
        if (Field<string>(window, "selectedPage") != "settings") throw new Exception("First-run output picker is unreachable");
        var radios = Descendants(Field<Grid>(window, "gameMode")).OfType<RadioButton>().ToArray();
        radios.Single(b => Equals(b.Tag, GameOutputMode.Switch2Pro)).IsChecked = true;
        pending.SetResult(xboxReport);
        await scan.WaitAsync(TimeSpan.FromSeconds(3));
        var start = Field<Button>(guide, "start");
        var repair = Field<Button>(guide, "repair");
        var driver = Field<Button>(guide, "driver");
        if (!modes.SequenceEqual(new[] { GameOutputMode.Xbox, GameOutputMode.Switch2Pro }) || !start.IsEnabled ||
            driver.Visibility == Visibility.Visible || !Field<TextBlock>(guide, "outputHelp").Text.Contains("Nintendo") ||
            Field<StackPanel>(guide, "checks").Children.OfType<TextBlock>().Any(t => t.Text.Contains("Xbox")))
            throw new Exception("Guide reused an Xbox scan after switching to Nintendo");
        Passed.Add("First-run device link opens settings and stale Xbox scans are discarded after a Nintendo selection");
        status.SetValue(manager, new EnhancementStatus(EnhancementPhase.NotInstalled, "需要安装 VIIPER"));
        guide.Update();
        if (driver.Visibility == Visibility.Visible || repair.Visibility != Visibility.Visible || start.IsEnabled ||
            Field<Button>(guide, "sync").Visibility == Visibility.Visible || Field<TextBlock>(guide, "connectionStatus").Text.Contains("开始连接"))
            throw new Exception("Guide prompts for Xbox or SYNC before Nintendo components are ready");
        Navigate(window, "overview");
        var repairAction = Field<Button>(Field<object>(window, "live"), "connectButton");
        if (!Equals(repairAction.Content, "检查输出组件")) throw new Exception("Overview prompts SYNC without Nintendo components");
        await InvokeAsync(repairAction);
        if (Field<string>(window, "selectedPage") != "settings" || service.Info.Phase != ConnectionPhase.Idle)
            throw new Exception("Nintendo component repair unexpectedly started a connection");
        status.SetValue(manager, new EnhancementStatus(EnhancementPhase.Cancelled, "已取消"));
        guide.Update();
        if (!start.IsEnabled || repair.Visibility == Visibility.Visible || driver.Visibility == Visibility.Visible)
            throw new Exception("Cancellation blocks the next Nintendo attempt");
        status.SetValue(manager, new EnhancementStatus(EnhancementPhase.Ready, "已就绪"));
        window.GetType().GetMethod("UpdateEnhancementUi", Private)!.Invoke(window, null);
        var connect = Field<Button>(window, "modeConnection");
        if (connect.Visibility != Visibility.Visible || !connect.IsEnabled || !Equals(connect.Content, "连接手柄") ||
            Field<Button>(window, "enhancementAction").Visibility != Visibility.Collapsed)
            throw new Exception("Ready output settings have no unique connection action");
        Passed.Add("Nintendo setup routes to component repair before SYNC, retries after cancellation and has a single connect action");
    }

    private static async Task CheckConnectionWorkflowAsync(MainWindow window, ControllerService service,
        AppSettings settings, ConnectionGuideView guide)
    {
        await CheckVerifiedOutputAsync();
        Navigate(window, "overview");
        var manager = Field<EnhancementService>(window, "enhancement");
        var status = manager.GetType().GetField("status", Private)!;
        await CheckOutputGuideAsync(window, service, settings, guide, manager);
        Navigate(window, "overview");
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
        guide.CheckEnvironment = _ => Task.FromResult(new EnvironmentReport(ok, ready, missing));
        try {
            var factory = new GameOutputFactory(() => throw new MissingDriverException(), _ => throw new OperationCanceledException());
            foreach (var mode in Enum.GetValues<GameOutputMode>()) {
                try { await using var output = await factory.CreateAsync(mode, default); throw new Exception("Expected output failure"); }
                catch (ConnectionFailure failure) when (failure.Remedy == (mode == GameOutputMode.Xbox ? ConnectionRemedy.Driver : ConnectionRemedy.Enhancement)
                    && !failure.Message.Contains("蓝牙")) { }
            }
            Passed.Add("An output failing after device discovery offers driver or enhancement recovery, not a Bluetooth timeout");
            settings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental;
            status.SetValue(manager, new EnhancementStatus(EnhancementPhase.Ready, "组件已就绪"));
            int commonCalls = 0;
            service.PreviewChecks = new(_ => Task.CompletedTask, _ => Task.FromResult(true),
                _ => { commonCalls++; return Task.FromResult(missing); });
            await Start(ConnectionPhase.Searching);
            Refresh();
            if (commonCalls != 0 || !service.Presentation.PlayStation || notice.Text.Contains("已连接"))
                throw new Exception("Ready enhancement requires ViGEmBus or calls searching connected");
            foreach (var phase in new[] { ConnectionPhase.Connected, ConnectionPhase.WaitingForInput, ConnectionPhase.Stopping }) {
                service.GetType().GetField("info", Private)!.SetValue(service, service.Info with { Phase = phase });
                Refresh();
                if (notice.Text.Contains("已连接") != (phase == ConnectionPhase.Connected)) throw new Exception("Stale phase " + phase);
            }
            await service.StopAsync();
            await guide.RefreshEnvironmentAsync();
            if (!Field<Button>(guide, "start").IsEnabled) throw new Exception("Guide blocks ready enhancement without common driver");
            settings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox; guide.Update();
            if (Field<Button>(guide, "start").IsEnabled) throw new Exception("Guide cached previous game mode");
            Passed.Add("Ready enhancement searches without ViGEmBus, mode changes refresh the guide and only connected means ready");
            settings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental;
            status.SetValue(manager, new EnhancementStatus(EnhancementPhase.Error, "增强不可用"));
            service.PreviewChecks = new(_ => Task.CompletedTask, _ => Task.FromResult(false),
                _ => Task.FromResult(new EnvironmentItem("通用驱动", true, "通用驱动就绪")));
            await Start(ConnectionPhase.Searching);
            if (!service.Presentation.Fallback || settings.RequestedOutput != NS2Pro.App.Services.GameOutputMode.DualSenseExperimental || Field<string>(window, "selectedPage") != "overview")
                throw new Exception("Failed enhancement blocks search or loses preference");
            Passed.Add("Failed enhancement reaches the actual Xbox search state without overwriting the preference");
            Navigate(window, "settings");
            var stop = Field<Button>(window, "modeConnection");
            RadioButton SelectedDevice() => Descendants(Field<Grid>(window, "gameMode")).OfType<RadioButton>().Single(r => r.IsChecked == true);
            if (!Equals(SelectedDevice().Tag, GameOutputMode.Xbox) || SelectedDevice().IsEnabled ||
                Field<Border>(window, "motionSettings").Visibility != Visibility.Collapsed ||
                Field<StackPanel>(window, "enhancementPanel").Visibility != Visibility.Collapsed ||
                !Field<TextBlock>(window, "modeHint").Text.Contains("Xbox") || !Equals(stop.Content, "取消连接"))
                throw new Exception("Fallback settings show the preference instead of the active Xbox device");
            await InvokeAsync(stop);
            for (int i = 0; i < 60 && !SelectedDevice().IsEnabled; i++) await Task.Delay(20);
            if (service.Info.Phase != ConnectionPhase.Idle || Field<string>(window, "selectedPage") != "settings" ||
                !SelectedDevice().IsEnabled || !Equals(SelectedDevice().Tag, GameOutputMode.DualSenseExperimental) ||
                settings.RequestedOutput != GameOutputMode.DualSenseExperimental)
                throw new Exception("Cancelling in settings lost the PS preference or navigated away");
            Passed.Add("Xbox fallback hides PS settings, cancellation restores DualSense in place");
            Navigate(window, "overview");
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
            window.GetType().GetMethod("UpdateStatus", Private)!.Invoke(window, [service.Info]);
            var live = Field<object>(window, "live");
            var guidance = (TextBlock)live.GetType().GetProperty("gameModeHelp")!.GetValue(live)!;
            guide.Update();
            if (service.Info.ActionText != "打开蓝牙设置" || !guidance.Text.Contains("蓝牙") ||
                guidance.Text.Contains("VIIPER") || Field<Button>(guide, "repair").Visibility == Visibility.Visible ||
                Field<Button>(guide, "bluetooth").Visibility != Visibility.Visible || Field<Button>(guide, "start").IsEnabled ||
                Field<Button>(guide, "driver").Visibility == Visibility.Visible)
                throw new Exception("Bluetooth failure is mistaken for a virtual output failure");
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
            settings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox;
            status.SetValue(manager, new EnhancementStatus(EnhancementPhase.Unchecked, "等待检测"));
        }
    }

    // Keep the README illustration reproducible, separate from the mock update and keyboard-focus checks.
    private static async Task CaptureOverviewAsync(MainWindow window, ControllerService controller, AppSettings settings)
    {
        if (!Environment.GetCommandLineArgs().Contains("--capture-layout")) return;
        Navigate(window, "overview");
        var info = controller.GetType().GetField("info", Private)!;
        var input = controller.GetType().GetField("input", Private)!;
        var original = controller.Info;
        var oldLayout = settings.Layout;
        var root = (FrameworkElement)window.Content;
        try {
            settings.Layout = ButtonLayout.Labels;
            window.GetType().GetMethod("UpdateMappingSummary", Private)!.Invoke(window, null);
            var connected = new ConnectionInfo(ConnectionPhase.Connected, "已连接", Hertz: 66.7, Reports: 133) { Output = GameOutputMode.Xbox };
            info.SetValue(controller, connected);
            input.SetValue(controller, new ControllerInput(new XboxReport { Buttons = 0x1000 }, default, default, default, default, 2, 0, 0, 80));
            Field<InputPerformance>(controller, "performance").RecordForward(Stopwatch.GetTimestamp() - Stopwatch.Frequency / 2000);
            window.GetType().GetMethod("UpdateStatus", Private)!.Invoke(window, [connected]);
            Field<Button>(Field<object>(window, "live"), "openTest").Focus(FocusState.Pointer);
            Field<ScrollViewer>(window, "pageScroll").ChangeView(null, 0, null, true);
            root.UpdateLayout();
            await Task.Delay(400);
            await Capture(root, "readme-overview.png");
        } finally {
            settings.Layout = oldLayout;
            info.SetValue(controller, original);
            input.SetValue(controller, null);
            Field<InputPerformance>(controller, "performance").Reset();
            window.GetType().GetMethod("UpdateStatus", Private)!.Invoke(window, [original]);
        }
    }

    private static async Task CheckJoyPairAsync(MainWindow window, ControllerService controller, AppSettings settings,
        Action<ConnectionInfo, ControllerInput?> set)
    {
        Navigate(window, "overview");
        var selector = Field<ComboBox>(Field<object>(window, "live"), "gripSelector");
        if (selector.Items.Count != 2 || !selector.IsEnabled) throw new Exception("Expected Pro and Joy-Con 2 pair in the selector");
        var old = settings.Grip;
        try {
            selector.SelectedIndex = (int)ControllerGrip.JoyPair;
            await Task.Delay(200);
            if (settings.Grip != ControllerGrip.JoyPair) throw new Exception("Joy-Con selector did not update settings");
            await Capture((FrameworkElement)window.Content, "joy-pair-idle.png");
            Navigate(window, "setup");
            if (Field<ComboBox>(Field<object>(window, "live"), "gripSelector").SelectedIndex != 1)
                throw new Exception("Guide and overview disagree about the selected controller");
            Navigate(window, "overview");
            var center = new StickCalibration(new(2048, 2048), new(1500, 1500), new(1500, 1500));
            long sampleAt = Stopwatch.GetTimestamp();
            using var stream = new InputStreamSession(timestamp: () => sampleAt);
            using var pad = new ProbePad();
            await using var pump = new ControllerInputPump(stream, pad, null, null, new(), settings,
                [center, center], (frame, _, _) => controller.GetType().GetField("input", Private)!.SetValue(controller, frame),
                () => { }, timestamp: () => sampleAt, grip: ControllerGrip.JoyPair);
            controller.GetType().GetField("inputPump", Private)!.SetValue(controller, pump);
            pump.ReceiveCompanion([0, 0x20, 8, 0, 7, 0, 8, 128], sampleAt);
            pump.ReceiveNative([0, 0x14, 2, 0, 7, 0, 8, 128], sampleAt);
            set(new(ConnectionPhase.Connected, "", null, 131, 80) { Output = GameOutputMode.Xbox }, controller.Input);
            var live = Field<object>(window, "live");
            var model = Field<ControllerFaceView>(live, "Model");
            if (pad.Updates != 1 || selector.IsEnabled || !Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(model).Contains("Joy-Con") ||
                Field<TextBlock>(live, "pairPower").Text != "左 80%   右 50%" || Field<TextBlock>(live, "rateTitle").Text != "合计回报率")
                throw new Exception("Merged view should lock selection and show both batteries independently");
            await Capture((FrameworkElement)window.Content, "joy-pair-connected.png");
            Navigate(window, "mapping");
            var rear = Field<object>(window, "rearEditor");
            if (((Border)rear.GetType().GetProperty("View")!.GetValue(rear)!).Visibility != Visibility.Collapsed)
                throw new Exception("Joy-Con 2 should not show Pro rear assignments");
            Navigate(window, "test");
            await Task.Delay(120);
            if (Field<TextBlock>(Field<object>(window, "live"), "modelTitle").Text != ControllerGrip.JoyPair.Name())
                throw new Exception("Test view still displays Pro");
            await Capture((FrameworkElement)window.Content, "joy-pair-test.png");
            Passed.Add("Joy-Con 2 selection, guide, paired view, separate batteries, mapping and tester");
        } finally {
            controller.GetType().GetField("inputPump", Private)!.SetValue(controller, null);
            set(new(ConnectionPhase.Idle, ""), null);
            Navigate(window, "overview");
            selector.SelectedIndex = (int)old;
            if (settings.Grip != old) throw new Exception("Could not switch back after stopping the pair");
        }
    }

    private static async Task CheckWindowsAsync(MainWindow window, ControllerService controller, AppSettings settings,
        ConnectionGuideView guide)
    {
        var root = (FrameworkElement)window.Content;
        var scroll = Field<ScrollViewer>(window, "pageScroll");
        var ok = new EnvironmentItem("Windows", true, "已就绪");
        guide.CheckEnvironment = _ => Task.FromResult(new EnvironmentReport(ok,
            new("蓝牙", true, "已就绪"), new("通用驱动", true, "已就绪")));
        settings.Layout = ButtonLayout.Labels;
        settings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox;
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
            CheckPreviewDisplay(window);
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
            if (Reading("physical") != "A" || Reading("output") != "A")
                throw new Exception("The live Xbox preview does not show A");
            settings.Layout = ButtonLayout.Positions;
            Set(new(ConnectionPhase.Connected, "已连接", Hertz: 65.6, Reports: 4705) { Output = GameOutputMode.DualSenseExperimental },
                new(new XboxReport { Buttons = 0x2000, LeftTrigger = 255 }, default, default, default, default, 2, 32, 0, 80));
            root.UpdateLayout();
            if (Reading("physical") != "A + ZL" || Reading("output") != "○ + L2" ||
                Math.Abs(model.TransformToVisual(scroll).TransformPoint(default).Y - origin.Y) > 1)
                throw new Exception("DualSense combination or preview alignment regressed");
            if (width == 1200 && Environment.GetCommandLineArgs().Contains("--capture-layout"))
                await Capture(root, $"test-dualsense-{width}.png");
            Set(new(ConnectionPhase.Connected,"已连接") { Output = GameOutputMode.Switch2Pro },
                new(default, default, default, default, default, 2, 0, 0x1b, 80) { NintendoButtons = 0x1b0002 });
            if (Reading("output") != "A + HOME + 截图 + GL + C" || Reading("outputName") != "Switch 2 Pro")
                throw new Exception("Native readout lost Nintendo-only keys");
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
            settings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental;
            Set(new(ConnectionPhase.Error, "未找到 ViGEmBus 驱动", Remedy: ConnectionRemedy.Driver));
            var xboxRecovery = Field<Button>(live, "xboxRecovery");
            if (!Equals(connect.Content, "检查 DualSense") || xboxRecovery.Visibility != Visibility.Visible ||
                !Equals(xboxRecovery.Content, "安装 Xbox 驱动"))
                throw new Exception("DualSense repair is not the primary action or the optional Xbox install is missing");
            await Inspect("driver", width, connect);
            if (xboxRecovery.TransformToVisual(scroll).TransformPoint(default).X + xboxRecovery.ActualWidth > scroll.ActualWidth)
                throw new Exception($"Backup driver action clips at {width}");
            settings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox;
            Set(new(ConnectionPhase.Error, "未找到 ViGEmBus 驱动", Remedy: ConnectionRemedy.Driver));
            if (!Equals(connect.Content, "安装 Xbox 驱动") || xboxRecovery.Visibility == Visibility.Visible)
                throw new Exception("Xbox-only recovery retained DualSense options");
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
        await Task.Delay(250);
        await CheckJoyPairAsync(window, controller, settings, Set);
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
