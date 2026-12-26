using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

internal static partial class Program
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly string Report = Path.Combine(AppContext.BaseDirectory, "dependency-smoke-result.json");
    private static readonly List<string> Passed = [];
    private sealed record TestReport(List<string> Passed, string? Error = null);
    [JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(TestReport))]
    private sealed partial class ReportContext : JsonSerializerContext { }

    [STAThread]
    private static void Main()
    {
        try {
            if (!Environment.GetCommandLineArgs().Contains("--preview-onboarding")) throw new Exception("Preview isolation is required");
            if (NS2Pro.Core.ControllerProtocol.CoreAbi != 3) throw new Exception("Unexpected Rust ABI");
            using var instance = new NS2Pro.App.Services.SingleInstance("Local\\NS2Pro.DependencySmoke." + Guid.NewGuid());
            WinRT.ComWrappersSupport.InitializeComWrappers();
            if (Environment.GetCommandLineArgs().Contains("--verify-audio")) {
                using var audio = new NS2Pro.App.Services.WindowsAudioDefaults();
                _ = audio.ReadDefaults();
                _ = audio.Endpoints();
                Passed.Add("Core Audio default roles and endpoints enumerated without changing devices");
            }
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) {
                ExperimentalBleChecks.Run();
                Passed.Add("Offline 7.5 ms BLE parameter projection and lifetime");
            }
            Application.Start(_ => {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                var app = new NS2Pro.App.App(instance);
                app.UnhandledException += (_, args) => { WriteFailure(args.Exception); args.Handled = true; app.Exit(); };
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                timer.Tick += async (_, _) => {
                    timer.Stop();
                    NS2Pro.App.MainWindow? window = null;
                    try {
                        window = (NS2Pro.App.MainWindow)typeof(NS2Pro.App.App).GetField("window", Private)!.GetValue(app)!;
                        if (window is null) throw new Exception("The real app did not create its window");
                        CheckPreviewDisplay(window);
                        Passed.Add("Actual application XAML resources and native window initialized");
                        if (Environment.GetCommandLineArgs().Contains("--verify-bluetooth")) {
                            await NS2Pro.App.Services.ControllerService.CheckBluetoothAsync(enable: false);
                            Passed.Add("WinRT BLE adapter and radio state read without scanning or pairing");
                        }
                        var navigation = (Microsoft.UI.Xaml.Controls.NavigationView)window.GetType().GetField("navigation", Private)!.GetValue(window)!;
                        if (navigation.MenuItems.OfType<Microsoft.UI.Xaml.Controls.NavigationViewItem>().Any(x => Equals(x.Tag, "setup"))) throw new Exception("Guide still occupies primary navigation");
                        var footer = navigation.FooterMenuItems.OfType<Microsoft.UI.Xaml.Controls.NavigationViewItem>().ToArray();
                        if (footer.Length != 2 || !Equals(footer[0].Tag, "setup") || !footer[0].SelectsOnInvoked || footer[1].SelectsOnInvoked)
                            throw new Exception("Guide/contact footer navigation is incorrect");
                        Passed.Add("Guide is selectable in the footer above the contact action");
                        foreach (var page in new[] { "overview", "setup", "test", "mapping", "settings" }) {
                            window.GetType().GetMethod("SelectPage", Private)!.Invoke(window, [page]);
                            window.Content.UpdateLayout();
                            if (!Equals(window.GetType().GetField("selectedPage", Private)!.GetValue(window), page)) throw new Exception("Page selection did not navigate: " + page);
                            if ((bool)window.GetType().GetField("pageFailed", Private)!.GetValue(window)!) throw new Exception("Page construction failed: " + page);
                            Passed.Add("Actual page and vector controls constructed: " + page);
                        }
                        var pages = (System.Collections.IDictionary)window.GetType().GetField("cachedPages", Private)!.GetValue(window)!;
                        object PageLive(string key) => pages[key]!.GetType().GetProperty("Live")!.GetValue(pages[key])!;
                        Dictionary<NS2Pro.Core.ButtonLayout, Microsoft.UI.Xaml.Controls.RadioButton> Options(string key) {
                            var controls = PageLive(key);
                            return (Dictionary<NS2Pro.Core.ButtonLayout, Microsoft.UI.Xaml.Controls.RadioButton>)controls.GetType().GetField("layoutOptions")!.GetValue(controls)!;
                        }
                        var overviewOptions = Options("overview"); var mappingOptions = Options("mapping");
                        var layoutSettings = (NS2Pro.App.Services.AppSettings)window.GetType().GetField("settings", Private)!.GetValue(window)!;
                        if (Environment.GetCommandLineArgs().Contains("--verify-screenshot"))
                            await CheckWindowScreenshot(window, layoutSettings);
                        // The isolated preview file may retain a different persona after an interrupted test.
                        layoutSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox;
                        layoutSettings.SwitchMotionEnabled = layoutSettings.DualSenseMotionEnabled = true;
                        window.GetType().GetMethod("UpdateMappingSummary", Private)!.Invoke(window, null);
                        var initialLayout = layoutSettings.Layout;
                        foreach (var selectedLayout in new[] { NS2Pro.Core.ButtonLayout.Positions, NS2Pro.Core.ButtonLayout.Labels }) {
                            overviewOptions[selectedLayout].IsChecked = true;
                            if (layoutSettings.Layout != selectedLayout || mappingOptions[selectedLayout].IsChecked != true ||
                                mappingOptions.Values.Count(x => x.IsChecked == true) != 1 || overviewOptions.Values.Count(x => x.IsChecked == true) != 1)
                                throw new Exception("Overview layout selection is not synchronized with mapping");
                        }
                        mappingOptions[NS2Pro.Core.ButtonLayout.Positions].IsChecked = true;
                        if (layoutSettings.Layout != NS2Pro.Core.ButtonLayout.Positions || overviewOptions[NS2Pro.Core.ButtonLayout.Positions].IsChecked != true)
                            throw new Exception("Mapping selection is not synchronized back to overview");
                        overviewOptions[initialLayout].IsChecked = true;
                        Passed.Add("Both overview presets update settings immediately; selection synchronizes in both directions with mapping");
                        window.GetType().GetMethod("SelectPage", Private)!.Invoke(window, ["overview"]);
                        window.Content.UpdateLayout();
                        var optionGroup = (Microsoft.UI.Xaml.Controls.StackPanel)overviewOptions.Values.First().Parent;
                        var optionBorder = (Microsoft.UI.Xaml.Controls.Border)optionGroup.Parent;
                        var mappingRow = (Microsoft.UI.Xaml.Controls.Grid)optionBorder.Parent;
                        var rowCard = mappingRow;
                        if (rowCard.ActualHeight > 85 || Microsoft.UI.Xaml.Controls.Grid.GetRow(optionBorder) != 0 || mappingRow.Children.Count != 2)
                            throw new Exception($"Overview preset is not a compact single row: {rowCard.ActualWidth} x {rowCard.ActualHeight}");
                        Passed.Add($"Overview presets share a compact row ({rowCard.ActualWidth:F0} x {rowCard.ActualHeight:F0}), without a separate edit button");
                        mappingRow.Width = 310; window.Content.UpdateLayout(); await Task.Delay(100); window.Content.UpdateLayout();
                        if (Microsoft.UI.Xaml.Controls.Grid.GetRow(optionBorder) != 1 || optionBorder.ActualWidth > 310)
                            throw new Exception("Narrow layout clips the preset selector");
                        mappingRow.Width = double.NaN; window.Content.UpdateLayout(); await Task.Delay(100); window.Content.UpdateLayout();
                        if (Microsoft.UI.Xaml.Controls.Grid.GetRow(optionBorder) != 0) throw new Exception("Wide layout did not return to one row");
                        Passed.Add("Narrow layout wraps without clipping and returns to one row when widened");
                        layoutSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox;
                        window.GetType().GetField("lastEnhancementStatus", Private)!.SetValue(window, null);
                        window.GetType().GetMethod("UpdateEnhancementUi", Private)!.Invoke(window, null);
                        var modes = (Microsoft.UI.Xaml.Controls.Grid)window.GetType().GetField("gameMode", Private)!.GetValue(window)!;
                        var panel = (Microsoft.UI.Xaml.Controls.StackPanel)window.GetType().GetField("enhancementPanel", Private)!.GetValue(window)!;
                        var choices = modes.Children.Cast<Microsoft.UI.Xaml.Controls.Border>().Select(x => (Microsoft.UI.Xaml.Controls.RadioButton)x.Child).ToArray();
                        if (choices.Length != 3 || panel.Visibility != Visibility.Collapsed) throw new Exception("Default game mode must stay compact");
                        Passed.Add("Default game mode stays compact with enhanced details hidden");
                        layoutSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental;
                        var manager = window.GetType().GetField("enhancement", Private)!.GetValue(window)!;
                        var setState = manager.GetType().GetMethod("Set", Private)!;
                        var refresh = window.GetType().GetMethod("UpdateEnhancementUi", Private)!;
                        var primary = (Microsoft.UI.Xaml.Controls.Button)window.GetType().GetField("enhancementAction", Private)!.GetValue(window)!;
                        var cancelButton = (Microsoft.UI.Xaml.Controls.Button)window.GetType().GetField("enhancementCancel", Private)!.GetValue(window)!;
                        var previewController = (NS2Pro.App.Services.ControllerService)window.GetType().GetField("controller", Private)!.GetValue(window)!;
                        var previewSettings = (NS2Pro.App.Services.AppSettings)window.GetType().GetField("settings", Private)!.GetValue(window)!;
                        window.GetType().GetMethod("SelectPage", Private)!.Invoke(window, ["overview"]);
                        window.Content.UpdateLayout();
                        var overviewText = string.Join("\n", Descendants((DependencyObject)window.Content).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Select(x => x.Text));
                        if (!overviewText.Contains("回报率") || !overviewText.Contains("本机转发耗时") ||
                            !Descendants((DependencyObject)window.Content).OfType<Microsoft.UI.Xaml.Controls.HyperlinkButton>().Any(x => Equals(x.Content, "更换手柄")))
                            throw new Exception("Overview lacks cadence, honest host timing or change-controller action");
                        Passed.Add("Overview offers real report cadence, host-only forwarding time and an explicit change-controller action");
                        var liveOverview = PageLive("overview");
                        var batteryLabel = (Microsoft.UI.Xaml.Controls.TextBlock)liveOverview.GetType().GetField("batteryText")!.GetValue(liveOverview)!;
                        var batteryState = (Microsoft.UI.Xaml.Controls.TextBlock)liveOverview.GetType().GetField("batteryState")!.GetValue(liveOverview)!;
                        var batteryIcon = (NS2Pro.App.Controls.BatteryIcon)liveOverview.GetType().GetProperty("batteryIcon")!.GetValue(liveOverview)!;
                        var lightning = (Microsoft.UI.Xaml.Shapes.Path)batteryIcon.GetType().GetField("lightning", Private)!.GetValue(batteryIcon)!;
                        var liveRefresh = window.GetType().GetMethod("UpdateLiveInput", Private)!;
                        var inputField = previewController.GetType().GetField("input", Private)!;
                        inputField.SetValue(previewController, new NS2Pro.Core.ControllerInput(default, default, default, default, default, 0, 0, 0, 60, true, true));
                        previewController.GetType().GetField("batteryIsSnapshot", Private)!.SetValue(previewController, true);
                        liveRefresh.Invoke(window, null);
                        if (batteryLabel.Text != "60%" || batteryState.Text != "上次读取" || batteryState.Visibility != Visibility.Visible || lightning.Visibility != Visibility.Collapsed ||
                            !((string)Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(batteryIcon)).Contains("不实时刷新"))
                            throw new Exception("FD2 snapshot looks like live battery/charging telemetry");
                        previewController.GetType().GetField("batteryIsSnapshot", Private)!.SetValue(previewController, false);
                        liveRefresh.Invoke(window, null);
                        if (lightning.Visibility != Visibility.Visible || batteryState.Text != "正在充电")
                            throw new Exception("Live native charging display regressed");
                        previewController.GetType().GetField("batteryUnavailable", Private)!.SetValue(previewController, true);
                        liveRefresh.Invoke(window, null);
                        if (batteryLabel.Text != "—" || lightning.Visibility != Visibility.Collapsed || batteryState.Visibility != Visibility.Collapsed)
                            throw new Exception("Missing native power info is presented as an invented percentage");
                        inputField.SetValue(previewController, null);
                        previewController.GetType().GetField("batteryUnavailable", Private)!.SetValue(previewController, false);
                        liveRefresh.Invoke(window, null);
                        Passed.Add("FD2 battery snapshot is labelled and has no stale charging animation; live charging and unknown power remain distinct");
                        var connectionRefresh = window.GetType().GetMethod("UpdateStatus", Private)!;
                        var infoField = previewController.GetType().GetField("info", Private)!;
                        var waitingInfo = new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.WaitingForInput, "输入中断，正在尝试恢复", Reports: 172);
                        infoField.SetValue(previewController, waitingInfo); connectionRefresh.Invoke(window, [waitingInfo]);
                        var currentButton = (Microsoft.UI.Xaml.Controls.Button)liveOverview.GetType().GetField("connectButton")!.GetValue(liveOverview)!;
                        var currentHz = (Microsoft.UI.Xaml.Controls.TextBlock)liveOverview.GetType().GetField("hzText")!.GetValue(liveOverview)!;
                        var outputHint = (Microsoft.UI.Xaml.Controls.TextBlock)liveOverview.GetType().GetField("outputStatus")!.GetValue(liveOverview)!;
                        if (!Equals(currentButton.Content, "断开 PC 连接") || currentHz.Text != "—" || !outputHint.Text.Contains("暂停输出"))
                            throw new Exception("Input loss looks ready or removes the explicit disconnect action");
                        var errorInfo = new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Error, "输入恢复失败，请重新连接");
                        infoField.SetValue(previewController, errorInfo); connectionRefresh.Invoke(window, [errorInfo]);
                        if (!Equals(currentButton.Content, "重试连接")) throw new Exception("Failed bounded recovery has no retry entry");
                        var idleInfo = new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Idle, "");
                        infoField.SetValue(previewController, idleInfo); connectionRefresh.Invoke(window, [idleInfo]);
                        Passed.Add("Input loss clears rate/readiness, keeps disconnect available, and failed recovery offers a fresh retry");
                        var motionRefresh = window.GetType().GetMethod("UpdateMotionUi", Private)!;
                        var motionCard = (Microsoft.UI.Xaml.Controls.Border)window.GetType().GetField("motionSettings", Private)!.GetValue(window)!;
                        var motionButton = (Microsoft.UI.Xaml.Controls.Button)window.GetType().GetField("motionCalibrate", Private)!.GetValue(window)!;
                        var motionCopy = (Microsoft.UI.Xaml.Controls.TextBlock)window.GetType().GetField("motionMessage", Private)!.GetValue(window)!;
                        var motionProgress = (Microsoft.UI.Xaml.Controls.ProgressBar)window.GetType().GetField("motionProgress", Private)!.GetValue(window)!;
                        var motionFirstUse = (Microsoft.UI.Xaml.Controls.Border)window.GetType().GetField("motionFirstUse", Private)!.GetValue(window)!;
                        var motionNextStep = (Microsoft.UI.Xaml.Controls.TextBlock)window.GetType().GetField("motionNextStep", Private)!.GetValue(window)!;
                        var savedPreference = previewSettings.RequestedOutput;
                        previewSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox;
                        layoutSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox;
                        motionRefresh.Invoke(window, null);
                        if (motionCard.Visibility != Visibility.Collapsed || motionButton.IsEnabled || !motionCopy.Text.Contains("DualSense"))
                            throw new Exception("Xbox exposes inactive motion settings or an enabled calibration action");
                        Passed.Add("Motion settings stay enhanced-only, and Xbox offers an honest DualSense prerequisite");
                        long motionNow = Stopwatch.GetTimestamp();
                        var motionSession = new NS2Pro.Core.MotionSession(timestamp: () => motionNow);
                        var motionPacket = new byte[63];
                        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(motionPacket.AsSpan(52), 4096);
                        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(motionPacket.AsSpan(54), 100);
                        motionSession.Submit(motionPacket, motionNow);
                        previewController.GetType().GetField("motion", Private)!.SetValue(previewController, motionSession);
                        previewController.GetType().GetField("info", Private)!.SetValue(previewController,
                            new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Connected, "体感界面隔离检查") { Output = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental });
                        layoutSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental;
                        window.GetType().GetMethod("OpenMotionTest", Private)!.Invoke(window, null);
                        motionRefresh.Invoke(window, null); window.Content.UpdateLayout();
                        if (!motionButton.IsEnabled || motionCard.Visibility != Visibility.Visible || !motionCopy.Text.Contains("六轴已就绪"))
                            throw new Exception("Fresh six-axis input did not enable its real calibration action");
                        var firstUseCopy = string.Join("\n", Descendants(motionFirstUse).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Select(x => x.Text));
                        if (motionFirstUse.Visibility != Visibility.Visible || !firstUseCopy.Contains("静置") || !firstUseCopy.Contains("Steam") || !firstUseCopy.Contains("启用键"))
                            throw new Exception("First-use guidance omits calibration or the game's own aiming setup");
                        var motionTestCard = (Microsoft.UI.Xaml.Controls.Border)((Microsoft.UI.Xaml.Controls.StackPanel)((Microsoft.UI.Xaml.Controls.Grid)motionButton.Parent).Parent).Parent;
                        if (motionTestCard.Visibility != Visibility.Visible || motionTestCard.ActualHeight <= 0) throw new Exception("Motion shortcut did not open the six-axis section");
                        if (Environment.GetCommandLineArgs().Contains("--capture-motion")) await Capture(motionTestCard, "motion-test-wide.png");
                        motionTestCard.Width = 340; window.Content.UpdateLayout(); await Task.Delay(100); window.Content.UpdateLayout();
                        if (Environment.GetCommandLineArgs().Contains("--capture-motion")) await Capture(motionTestCard, "motion-test-narrow.png");
                        previewController.GetType().GetField("info", Private)!.SetValue(previewController,
                            new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Stopping, "正在断开"));
                        motionRefresh.Invoke(window, null);
                        if (motionButton.IsEnabled || previewController.CalibrateMotion()) throw new Exception("A disconnecting session accepts a new calibration");
                        previewController.GetType().GetField("info", Private)!.SetValue(previewController,
                            new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Connected, "已连接") { Output = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental });
                        if (!previewController.CalibrateMotion()) throw new Exception("The visible action cannot start static calibration");
                        motionRefresh.Invoke(window, null);
                        if (motionButton.IsEnabled || motionProgress.Visibility != Visibility.Visible || !Equals(motionButton.Content, "正在校准…"))
                            throw new Exception("Calibration progress or repeated-click prevention is missing");
                        for (uint i = 1; i <= 145; i++) {
                            motionNow += Stopwatch.Frequency * 15 / 1000;
                            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(motionPacket, i);
                            motionSession.Submit(motionPacket, motionNow);
                        }
                        motionRefresh.Invoke(window, null);
                        if (motionFirstUse.Visibility != Visibility.Collapsed || motionProgress.Visibility != Visibility.Collapsed || !motionNextStep.Text.Contains("游戏／Steam"))
                            throw new Exception("Completed calibration retains onboarding or lacks the next game setup step");
                        var savedCopy = (Microsoft.UI.Xaml.Controls.TextBlock)window.GetType().GetField("motionMetrics", Private)!.GetValue(window)!;
                        if (savedCopy.Text.Contains("已保存")) throw new Exception("Unsaved calibration claims persistence");
                        Passed.Add("First-use motion steps disappear after successful calibration, with an explicit game/Steam setup handoff");
                        motionSession.Clear(); motionRefresh.Invoke(window, null);
                        if (motionButton.IsEnabled || motionProgress.Visibility != Visibility.Collapsed)
                            throw new Exception("Lost input leaves a stale calibration state in the UI");
                        motionTestCard.Width = double.NaN;
                        Passed.Add("Real six-axis test controls show motion, static calibration progress and immediate disconnect reset at wide/narrow widths");
                        previewController.GetType().GetField("motion", Private)!.SetValue(previewController, null);
                        previewController.GetType().GetField("info", Private)!.SetValue(previewController,
                            new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Idle, ""));
                        previewSettings.RequestedOutput = savedPreference;
                        layoutSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental;
                        window.GetType().GetMethod("SelectPage", Private)!.Invoke(window, ["overview"]);
                        string diagnostics = await NS2Pro.App.Services.DiagnosticService.CollectAsync(previewSettings, previewController,
                            (NS2Pro.App.Services.EnhancementService)manager, ["设备 AA:BB:CC:DD:EE:FF · " + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)]);
                        if (!diagnostics.Contains("回报率") || !diagnostics.Contains("本机转发") || !diagnostics.Contains("输入会话：") || !diagnostics.Contains("电量读取：") ||
                            !diagnostics.Contains("蓝牙适配器：") || diagnostics.Contains("Property key syntax error") ||
                            diagnostics.Contains("AA:BB:CC:DD:EE:FF") || diagnostics.Contains(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
                            throw new Exception("Diagnostics omit timing or expose the user directory / full controller address");
                        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "diagnostics-check.txt"), diagnostics);
                        Passed.Add("Real Windows diagnostics collect system / mode / timing data and redact private paths and controller addresses");
                        setState.Invoke(manager, [NS2Pro.App.Services.EnhancementPhase.NotInstalled, "还需安装 VIIPER 和 USBIP 驱动。", 0d, ""]);
                        refresh.Invoke(window, null);
                        choices[1].IsChecked = true;
                        window.GetType().GetMethod("SelectPage", Private)!.Invoke(window, ["settings"]);
                        window.Content.UpdateLayout();
                        var advanced = panel.Children.OfType<Microsoft.UI.Xaml.Controls.Expander>().Last();
                        advanced.IsExpanded = true; window.Content.UpdateLayout();
                        var usage = ((Microsoft.UI.Xaml.Controls.StackPanel)advanced.Content).Children.OfType<Microsoft.UI.Xaml.Controls.Border>().Single();
                        var copy = string.Join("\n", Descendants(usage).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Select(x => x.Text));
                        if (panel.Visibility != Visibility.Visible || !copy.Contains("PS 图标") || !copy.Contains("ABXY") || copy.Contains("声音") || copy.Contains("麦克风"))
                            throw new Exception("Enhanced mode must retain PS-icon guidance without obsolete audio reminders");
                        if (Descendants(usage).OfType<Microsoft.UI.Xaml.Controls.HyperlinkButton>().Any())
                            throw new Exception("Enhanced guidance retains an obsolete sound settings link");
                        Passed.Add("Enhanced selection retains PS-icon limitations without obsolete audio reminders or sound settings links");
                        if (Environment.GetCommandLineArgs().Contains("--capture-enhancement")) await Capture(usage, "enhancement-guidance-wide.png");
                        panel.Width = 340; window.Content.UpdateLayout(); await Task.Delay(100); window.Content.UpdateLayout();
                        if (usage.ActualWidth > 340 || Descendants(usage).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Any(x => x.ActualWidth > usage.ActualWidth))
                            throw new Exception("Enhanced guidance clips at narrow widths");
                        if (Environment.GetCommandLineArgs().Contains("--capture-enhancement")) await Capture(usage, "enhancement-guidance-narrow.png");
                        panel.Width = double.NaN; window.Content.UpdateLayout();
                        window.GetType().GetMethod("SelectPage", Private)!.Invoke(window, ["overview"]);
                        var overviewLive = PageLive("overview");
                        var overviewNotice = (Microsoft.UI.Xaml.Controls.Border)overviewLive.GetType().GetField("enhancedUsageNotice")!.GetValue(overviewLive)!;
                        var refreshOverview = window.GetType().GetMethod("UpdateOverviewModeHint", Private)!;
                        previewSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental;
                        refreshOverview.Invoke(window, null);
                        if (overviewNotice.Visibility != Visibility.Collapsed)
                            throw new Exception("PS icon guidance obscures component repair");
                        setState.Invoke(manager, [NS2Pro.App.Services.EnhancementPhase.Ready, "VIIPER 已就绪", 0d, ""]);
                        refreshOverview.Invoke(window, null); window.Content.UpdateLayout(); await Task.Delay(100);
                        var overviewCopy = string.Join("\n", Descendants(overviewNotice).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Select(x => x.Text));
                        if (overviewNotice.Visibility != Visibility.Visible || !overviewCopy.Contains("PS 图标") || !overviewCopy.Contains("PlayStation DualSense") || overviewCopy.Contains("声音") || overviewCopy.Contains("麦克风"))
                            throw new Exception("Active enhanced output lacks its overview reminder");
                        if (Environment.GetCommandLineArgs().Contains("--capture-enhancement")) await Capture((FrameworkElement)window.Content, "enhancement-overview.png");
                        var audioEntry = Field<Microsoft.UI.Xaml.Controls.HyperlinkButton>(overviewLive, "audioRefreshEntry");
                        var motionEntry = Field<Microsoft.UI.Xaml.Controls.HyperlinkButton>(overviewLive, "motionEntry");
                        var shortcuts = Field<Microsoft.UI.Xaml.Controls.StackPanel>(overviewLive, "enhancedActions");
                        if (audioEntry.Visibility != Visibility.Collapsed) throw new Exception("Audio switching is offered before connecting");
                        var changeMode = window.GetType().GetMethod("SelectGameModeAsync", Private)!;
                        choices[2].IsChecked = true;
                        await Task.Delay(50);
                        if (previewSettings.RequestedOutput != NS2Pro.App.Services.GameOutputMode.Switch2Pro)
                            throw new Exception("Selecting Nintendo did not update the requested device");
                        window.Content.UpdateLayout();
                        if (choices[2].IsChecked != true || !Equals(choices[2].Tag, NS2Pro.App.Services.GameOutputMode.Switch2Pro) ||
                            overviewNotice.Visibility != Visibility.Collapsed || optionBorder.Visibility != Visibility.Collapsed ||
                            motionEntry.Visibility != Visibility.Visible || audioEntry.Visibility != Visibility.Collapsed)
                            throw new Exception("Nintendo overview leaked layout choices, PlayStation notice or audio tools");
                        advanced.IsExpanded = false;
                        foreach (string page in new[] { "settings", "mapping", "overview" }) {
                            window.GetType().GetMethod("SelectPage", Private)!.Invoke(window, [page]);
                            window.Content.UpdateLayout();
                            await Task.Delay(360);
                            if (page == "mapping") {
                                var card = Field<Microsoft.UI.Xaml.Controls.StackPanel>(window, "page").Children.Single(y=>Descendants(y).OfType<Microsoft.UI.Xaml.Controls.ComboBox>().Any(x=>x.Name=="TouchpadC"));
                                if(card.Visibility!=Visibility.Collapsed) throw new Exception("Nintendo showed PS mapping");
                            }
                            if (Environment.GetCommandLineArgs().Contains("--capture-layout"))
                                await Capture((FrameworkElement)window.Content, $"nintendo-{page}.png");
                        }
                        var sensorToggle = Field<Microsoft.UI.Xaml.Controls.ToggleSwitch>(window, "motionToggle");
                        sensorToggle.IsOn = false;
                        if (previewSettings.SwitchMotionEnabled || !previewSettings.DualSenseMotionEnabled)
                            throw new Exception("Nintendo sensor switch affected the PlayStation profile");
                        await (Task)changeMode.Invoke(window, [NS2Pro.App.Services.GameOutputMode.DualSenseExperimental])!;
                        if (!sensorToggle.IsOn || previewSettings.SwitchMotionEnabled || !previewSettings.DualSenseMotionEnabled)
                            throw new Exception("Switching back did not restore the PlayStation sensor switch");
                        previewSettings.SwitchMotionEnabled = true;
                        Passed.Add("Nintendo and PlayStation sensor toggles are synchronized independently");
                        Navigate(window,"mapping");
                        await Task.Delay(250);
                        var touch = Descendants(window.Content).OfType<Microsoft.UI.Xaml.Controls.ComboBox>().Single(x=>x.Name=="TouchpadC");
                        if(touch.ActualWidth<125 || touch.Items.Count!=6 || touch.SelectedIndex!=0) throw new Exception("PS C mapping missing");
                        touch.SelectedIndex=3;
                        if(previewSettings.TouchpadC!=NS2Pro.Core.TouchpadAction.SwipeLeft) throw new Exception("PS C mapping not saved");
                        touch.SelectedIndex=0;
                        if (Environment.GetCommandLineArgs().Contains("--capture-layout")) await Capture((FrameworkElement)window.Content,"ps-touchpad.png");
                        Navigate(window,"overview");
                        Passed.Add("PS C mapping switches between touchpad press and directional gesture");
                        Navigate(window,"test");
                        var rumbleTab = Descendants(window.Content).OfType<Microsoft.UI.Xaml.Controls.RadioButton>().Single(b=>Equals(b.Content,"震动"));
                        rumbleTab.IsChecked = true;
                        await Task.Delay(250);
                        var psDemo = Descendants(window.Content).OfType<Microsoft.UI.Xaml.Controls.Button>().Single(b=>b.Name=="TestDualSenseHd");
                        if(psDemo.ActualWidth<90 || psDemo.IsEnabled) throw new Exception("PS tactile preview entry must be visible but disabled until connected");
                        if (Environment.GetCommandLineArgs().Contains("--capture-layout")) await Capture((FrameworkElement)window.Content,"ps-hd-test.png");
                        Descendants(window.Content).OfType<Microsoft.UI.Xaml.Controls.RadioButton>().Single(b=>Equals(b.Content,"按键与摇杆")).IsChecked=true;
                        Navigate(window,"overview");
                        Passed.Add("PS tactile preview visible under DualSense and disabled until a real feedback channel opens");
                        if (optionBorder.Visibility != Visibility.Visible || !Equals(overviewOptions[NS2Pro.Core.ButtonLayout.Positions].Content, "PlayStation"))
                            throw new Exception("Cached overview does not recover PlayStation layout after Nintendo");
                        Passed.Add("Switch 2 Pro has fixed layout, motion and no PlayStation/audio actions. Returning restores PS layout.");
                        bool savedMotion = previewSettings.DualSenseMotionEnabled;
                        previewSettings.DualSenseMotionEnabled = true;
                        var enhancedInfo = new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Connected, "已连接") {
                            Output = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental };
                        infoField.SetValue(previewController, enhancedInfo);
                        refreshOverview.Invoke(window, null); window.Content.UpdateLayout();
                        if (shortcuts.Visibility != Visibility.Visible || audioEntry.Visibility != Visibility.Visible || motionEntry.Visibility != Visibility.Visible ||
                            !Equals(audioEntry.Content, "重新切换声音输出") || shortcuts.Orientation != Microsoft.UI.Xaml.Controls.Orientation.Horizontal)
                            throw new Exception("Connected enhanced output lacks adjacent motion and audio actions");
                        if (Environment.GetCommandLineArgs().Contains("--capture-enhancement")) {
                            window.GetType().GetMethod("UpdateStatus", Private)!.Invoke(window, [enhancedInfo]);
                            window.Content.UpdateLayout(); await Task.Delay(120);
                            await Capture((FrameworkElement)window.Content, "enhancement-audio.png");
                        }
                        shortcuts.Width = 270; window.Content.UpdateLayout(); await Task.Delay(100); window.Content.UpdateLayout();
                        if (shortcuts.Orientation != Microsoft.UI.Xaml.Controls.Orientation.Vertical || audioEntry.ActualWidth > shortcuts.ActualWidth ||
                            motionEntry.ActualWidth > shortcuts.ActualWidth || audioEntry.ActualHeight <= 0)
                            throw new Exception("Narrow enhanced shortcuts clip or overlap");
                        shortcuts.Width = double.NaN;
                        previewSettings.DualSenseMotionEnabled = false;
                        refreshOverview.Invoke(window, null);
                        if (motionEntry.Visibility != Visibility.Collapsed || audioEntry.Visibility != Visibility.Visible || shortcuts.Visibility != Visibility.Visible)
                            throw new Exception("Turning off motion removes audio recovery");
                        infoField.SetValue(previewController, enhancedInfo with { Phase = NS2Pro.App.Services.ConnectionPhase.WaitingForInput });
                        refreshOverview.Invoke(window, null);
                        if (audioEntry.Visibility != Visibility.Collapsed || shortcuts.Visibility != Visibility.Collapsed)
                            throw new Exception("Paused input leaves audio recovery or an empty action row");
                        previewSettings.DualSenseMotionEnabled = savedMotion;
                        infoField.SetValue(previewController, enhancedInfo with { Output = NS2Pro.App.Services.GameOutputMode.Xbox });
                        refreshOverview.Invoke(window, null);
                        if (audioEntry.Visibility != Visibility.Collapsed || shortcuts.Visibility != Visibility.Collapsed)
                            throw new Exception("Xbox fallback offers audio recovery or keeps an empty row");
                        infoField.SetValue(previewController, idleInfo);
                        window.GetType().GetMethod("UpdateStatus", Private)!.Invoke(window, [idleInfo]);
                        Passed.Add("Audio switching follows the connected output, survives disabled motion and shares a responsive action row");
                        previewSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox;
                        refreshOverview.Invoke(window, null);
                        layoutSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox;
                        window.GetType().GetField("lastEnhancementStatus", Private)!.SetValue(window, null); refresh.Invoke(window, null);
                        if (overviewNotice.Visibility != Visibility.Collapsed || panel.Visibility != Visibility.Collapsed)
                            throw new Exception("Common output retains irrelevant enhanced-mode warnings");
                        Passed.Add("Compact guidance follows the actual output mode, common mode hides it, and narrow text wraps without clipping");
                        previewSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental;
                        previewController.GetType().GetField("info", Private)!.SetValue(previewController,
                            new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Searching, "本次使用通用兼容") { Output = NS2Pro.App.Services.GameOutputMode.Xbox });
                        refreshOverview.Invoke(window, null);
                        if (overviewNotice.Visibility != Visibility.Collapsed || previewSettings.RequestedOutput != NS2Pro.App.Services.GameOutputMode.DualSenseExperimental)
                            throw new Exception("Fallback either shows the wrong actual output or overwrites preference");
                        previewController.GetType().GetField("info", Private)!.SetValue(previewController, new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Idle, ""));
                        var guide = window.GetType().GetField("connectionGuide", Private)!.GetValue(window)!;
                        guide.GetType().GetMethod("Update")!.Invoke(guide, null);
                        if (!((Microsoft.UI.Xaml.Controls.TextBlock)guide.GetType().GetField("outputHelp", Private)!.GetValue(guide)!).Text.Contains("DualSense"))
                            throw new Exception("Guide still labels enhanced output as Xbox");
                        previewSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.Xbox;
                        Passed.Add("Fallback displays the effective output while keeping preference; the guide describes the selected DualSense mode accurately");
                        layoutSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental;
                        window.GetType().GetField("lastEnhancementStatus", Private)!.SetValue(window, null); refresh.Invoke(window, null);
                        previewSettings.ManageHapticBackend = true;
                        foreach (var phase in Enum.GetValues<NS2Pro.App.Services.EnhancementPhase>()) {
                            setState.Invoke(manager, [phase, "界面状态检查", .45, "检查详情"]); refresh.Invoke(window, null); window.Content.UpdateLayout();
                            var progress = (Microsoft.UI.Xaml.Controls.ProgressBar)window.GetType().GetField("enhancementProgress", Private)!.GetValue(window)!;
                            var status = (NS2Pro.App.Services.EnhancementStatus)manager.GetType().GetProperty("Status")!.GetValue(manager)!;
                            if ((progress.Visibility == Visibility.Visible) != status.Busy) throw new Exception("Incorrect progress state " + phase);
                            if (phase == NS2Pro.App.Services.EnhancementPhase.InstallingDriver && cancelButton.IsEnabled) throw new Exception("Driver installer can be forcibly interrupted");
                            if (phase is NS2Pro.App.Services.EnhancementPhase.RestartRequired or NS2Pro.App.Services.EnhancementPhase.Conflict && !Equals(primary.Content, "重新检测")) throw new Exception("Incorrect recovery action " + phase);
                        }
                        Passed.Add("All enhancement states construct; progress, restart/conflict recovery and installer cancellation agree");
                        var installHelp = (Microsoft.UI.Xaml.Controls.TextBlock)window.GetType().GetField("installHint", Private)!.GetValue(window)!;
                        var problem = (Microsoft.UI.Xaml.Controls.Expander)window.GetType().GetField("enhancementIssue", Private)!.GetValue(window)!;
                        var statusField = manager.GetType().GetField("status", Private)!;
                        statusField.SetValue(manager, NS2Pro.App.Services.EnhancementStatus.PrerequisiteIssue(NS2Pro.App.Services.EnhancementComponents.DriverVersion, true, false));
                        refresh.Invoke(window, null);
                        if (!Equals(primary.Content, "安装 VIIPER 后端 · 约 4 MB") || installHelp.Visibility != Visibility.Visible || !installHelp.Text.Contains("无需重启"))
                            throw new Exception("Backend-only installation unnecessarily asks for driver setup or reboot");
                        statusField.SetValue(manager, NS2Pro.App.Services.EnhancementStatus.PrerequisiteIssue(NS2Pro.App.Services.EnhancementComponents.DriverVersion, false, false, "CLI failure"));
                        refresh.Invoke(window, null);
                        if (!Equals(primary.Content, "重新检测") || installHelp.Visibility != Visibility.Collapsed || problem.Visibility != Visibility.Visible)
                            throw new Exception("Driver diagnostic error is presented as an installation");
                        previewSettings.ManageHapticBackend = false;
                        setState.Invoke(manager, [NS2Pro.App.Services.EnhancementPhase.Error, "外部后端未启动", 0d, "未找到本机服务"]);
                        refresh.Invoke(window, null);
                        await ((Task)window.GetType().GetMethod("RunEnhancementActionAsync", Private)!.Invoke(window, null)!).WaitAsync(TimeSpan.FromSeconds(5));
                        var automaticToggle = (Microsoft.UI.Xaml.Controls.ToggleSwitch)window.GetType().GetField("automaticBackend", Private)!.GetValue(window)!;
                        if (!previewSettings.ManageHapticBackend || !automaticToggle.IsOn || ((NS2Pro.App.Services.EnhancementService)manager).Status.Phase != NS2Pro.App.Services.EnhancementPhase.Unchecked || installHelp.Visibility != Visibility.Collapsed)
                            throw new Exception("Switch-to-managed action retains external state or implies installation");
                        if (!Equals(automaticToggle.Header, "自动管理 VIIPER（推荐）") || !Equals(automaticToggle.OnContent, "由本应用启动和管理"))
                            throw new Exception("Automatic management toggle does not describe the enabled state");
                        var manualPort = (Microsoft.UI.Xaml.Controls.NumberBox)window.GetType().GetField("backendPort", Private)!.GetValue(window)!;
                        automaticToggle.IsOn = false; await Task.Delay(50);
                        if (previewSettings.ManageHapticBackend || NS2Pro.App.Services.AppSettings.Load().ManageHapticBackend || manualPort.Visibility != Visibility.Visible)
                            throw new Exception("Switching off fails to persist manual ownership or reveal its port");
                        automaticToggle.IsOn = true; await Task.Delay(50);
                        if (!previewSettings.ManageHapticBackend || !NS2Pro.App.Services.AppSettings.Load().ManageHapticBackend || manualPort.Visibility != Visibility.Collapsed)
                            throw new Exception("Switching on fails to persist automatic ownership or hide the manual port");
                        setState.Invoke(manager, [NS2Pro.App.Services.EnhancementPhase.Checking, "正在检测", 0d, ""]); refresh.Invoke(window, null);
                        automaticToggle.IsOn = false;
                        if (automaticToggle.IsEnabled || !automaticToggle.IsOn || !previewSettings.ManageHapticBackend)
                            throw new Exception("Busy state accepts an ownership change or leaves the switch visually reversed");
                        setState.Invoke(manager, [NS2Pro.App.Services.EnhancementPhase.Unchecked, "尚未检测", 0d, ""]);
                        previewController.GetType().GetField("info", Private)!.SetValue(previewController, new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Preparing, "正在准备连接")); refresh.Invoke(window, null);
                        automaticToggle.IsOn = false;
                        if (automaticToggle.IsEnabled || !automaticToggle.IsOn || !previewSettings.ManageHapticBackend)
                            throw new Exception("Starting connection allows the management toggle to contradict settings");
                        previewController.GetType().GetField("info", Private)!.SetValue(previewController, new NS2Pro.App.Services.ConnectionInfo(NS2Pro.App.Services.ConnectionPhase.Idle, ""));
                        window.GetType().GetField("lastEnhancementStatus", Private)!.SetValue(window, null); refresh.Invoke(window, null);
                        Passed.Add("Automatic toggle on/off agrees with ownership, saved settings and manual port; busy/connecting changes revert consistently");
                        previewSettings.RequestedOutput = NS2Pro.App.Services.GameOutputMode.DualSenseExperimental;
                        setState.Invoke(manager, [NS2Pro.App.Services.EnhancementPhase.Ready, "已就绪", 0d, ""]);
                        await ((Task)window.GetType().GetMethod("ChangeBackendSettingsAsync", Private)!.Invoke(window, [false, 4567, false])!).WaitAsync(TimeSpan.FromSeconds(5));
                        if (previewSettings.RequestedOutput != NS2Pro.App.Services.GameOutputMode.DualSenseExperimental || ((NS2Pro.App.Services.EnhancementService)manager).Status.Ready || !Equals(primary.Content, "检测已有后端"))
                            throw new Exception("Changing backend ownership/port retains stale readiness");
                        await ((Task)window.GetType().GetMethod("ChangeBackendSettingsAsync", Private)!.Invoke(window, [true, 3242, false])!).WaitAsync(TimeSpan.FromSeconds(5));
                        Passed.Add("Managed action, backend-only install, driver failure details and changed-port readiness follow distinct paths");
                        setState.Invoke(manager, [NS2Pro.App.Services.EnhancementPhase.NotInstalled, "还需安装 VIIPER 和 USBIP 驱动。", 0d, ""]);
                        refresh.Invoke(window, null);
                        if (Environment.GetCommandLineArgs().Contains("--inspect-enhancement")) {
                            choices[1].IsChecked = true;
                            window.GetType().GetMethod("OpenOutputSettings", Private)!.Invoke(window, null);
                            await Task.Delay(TimeSpan.FromSeconds(90));
                        }
                        var service = window.GetType().GetField("controller", Private)!.GetValue(window)!;
                        var info = service.GetType().GetProperty("Info")!.GetValue(service)!;
                        if (info.GetType().GetProperty("Phase")!.GetValue(info)!.ToString() != "Idle") throw new Exception("Unexpected hardware connection attempt");
                        Passed.Add("No hardware connection was started");
                        var textSource = new Microsoft.UI.Xaml.Controls.TextBlock { Text = "长按顶部 SYNC，直到指示灯闪烁。", FontSize = 14 };
                        var inlineHint = NS2Pro.App.Controls.SyncHint.ForText(textSource);
                        var paragraph = (Microsoft.UI.Xaml.Documents.Paragraph)inlineHint.Blocks[0];
                        if (paragraph.Inlines.Count != 3 || paragraph.Inlines[0] is not Microsoft.UI.Xaml.Documents.Run prefix ||
                            !prefix.Text.EndsWith("SYNC\u2060") ||
                            paragraph.Inlines[1] is not Microsoft.UI.Xaml.Documents.InlineUIContainer container ||
                            container.Child is not Microsoft.UI.Xaml.Controls.Button hintButton ||
                            !Equals(Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(hintButton), NS2Pro.App.Controls.SyncHint.Location))
                            throw new Exception("SYNC is not in the surrounding text flow with an adjacent hint");
                        textSource.Text = "已连接";
                        if (paragraph.Inlines.Count != 1 || paragraph.Inlines[0] is not Microsoft.UI.Xaml.Documents.Run) throw new Exception("Stale inline hint after state changed");
                        Passed.Add("SYNC shares the surrounding text baseline, with a joined hint; ordinary status has no stale hint");
                        await CheckConnectionWorkflowAsync(window, previewController, previewSettings, (NS2Pro.App.Controls.ConnectionGuideView)guide);
                        await CaptureOverviewAsync(window, previewController, previewSettings);
                        var showUpdate = window.GetType().GetMethod("ShowUpdateResult", Private)!;
                        var installedVersion = typeof(NS2Pro.App.MainWindow).Assembly.GetName().Version!;
                        var nextVersion = new Version(installedVersion.Major, installedVersion.Minor + 1, 0).ToString();
                        showUpdate.Invoke(window, [new NS2Pro.App.Services.UpdateCheckResult(NS2Pro.App.Services.UpdateCheckState.Available, nextVersion)]);
                        window.Content.UpdateLayout();
                        var notice = (Microsoft.UI.Xaml.Controls.InfoBar)window.GetType().GetField("updateNotice", Private)!.GetValue(window)!;
                        if (!notice.IsOpen || notice.Visibility != Visibility.Visible || notice.Title != $"发现新版本 v{nextVersion}") throw new Exception("Update banner did not open");
                        if (notice.ActionButton is not Microsoft.UI.Xaml.Controls.Button { Content: "更新并重启应用" } ||
                            Field<Microsoft.UI.Xaml.Controls.Button>(window, "cardUpdate").Visibility != Visibility.Visible)
                            throw new Exception("The banner and settings must both provide an install action");
                        var downloadBar = Field<Microsoft.UI.Xaml.Controls.ProgressBar>(window, "updateProgress");
                        var reportProgress = window.GetType().GetMethod("ReportDownload", Private)!;
                        reportProgress.Invoke(window, [new NS2Pro.App.Services.UpdateProgress(512, 1024)]);
                        if (downloadBar.IsIndeterminate || downloadBar.Value != 50 || !notice.Message.Contains("50%")) throw new Exception("No download downloadBar");
                        reportProgress.Invoke(window, [new NS2Pro.App.Services.UpdateProgress(1024, null, true)]);
                        if (!downloadBar.IsIndeterminate || !notice.Message.Contains("校验")) throw new Exception("Verification should be visible");
                        showUpdate.Invoke(window, [new NS2Pro.App.Services.UpdateCheckResult(NS2Pro.App.Services.UpdateCheckState.Available, nextVersion) { InvalidAsset = true }]);
                        if (notice.ActionButton is not Microsoft.UI.Xaml.Controls.HyperlinkButton link ||
                            link.NavigateUri.AbsoluteUri != NS2Pro.App.Services.UpdateService.ReleasesUrl ||
                            Field<Microsoft.UI.Xaml.Controls.Button>(window, "cardUpdate").Visibility != Visibility.Collapsed)
                            throw new Exception("Missing asset must only offer the fixed Release link");
                        showUpdate.Invoke(window, [new NS2Pro.App.Services.UpdateCheckResult(NS2Pro.App.Services.UpdateCheckState.Available, nextVersion)]);
                        Passed.Add("One-click updates and digest verification progress, manual fallback without valid assets");
                        await CheckHighRateViewAsync(window, previewController, previewSettings);
                        await CheckWindowsAsync(window, previewController, previewSettings, (NS2Pro.App.Controls.ConnectionGuideView)guide);
                        notice.IsOpen = false;
                        if (notice.Visibility != Visibility.Collapsed) throw new Exception("Dismissed update notice reserves layout space");
                        showUpdate.Invoke(window, [new NS2Pro.App.Services.UpdateCheckResult(NS2Pro.App.Services.UpdateCheckState.Available, nextVersion)]);
                        showUpdate.Invoke(window, [new NS2Pro.App.Services.UpdateCheckResult(NS2Pro.App.Services.UpdateCheckState.Current, installedVersion.ToString(3))]);
                        if (notice.IsOpen || notice.Visibility != Visibility.Collapsed) throw new Exception("Withdrawn update leaves a stale banner");
                        Passed.Add("Update notice dismisses and clears if the current version needs no update");
                        CheckPreviewDisplay(window);
                        var modules = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().ToArray();
                        foreach (var name in new[] { "Microsoft.ui.xaml.dll", "Microsoft.WindowsAppRuntime.dll", "Microsoft.UI.Windowing.Core.dll", "ns2pro_core.dll" }) {
                            var module = modules.FirstOrDefault(m => string.Equals(m.ModuleName, name, StringComparison.OrdinalIgnoreCase));
                            if (module is null || !Path.GetDirectoryName(module.FileName)!.Equals(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                                throw new Exception("Expected app-local runtime module: " + name);
                            Passed.Add("Loaded app-local runtime: " + name);
                        }
                        WriteReport();
                        if (Environment.GetCommandLineArgs().Contains("--inspect-overview")) {
                            window.GetType().GetMethod("SelectPage", Private)!.Invoke(window, ["overview"]);
                            await Task.Delay(TimeSpan.FromSeconds(90));
                        }

                    } catch (Exception error) { WriteFailure(error); }
                    finally {
                        if (window is not null) await (Task)window.GetType().GetMethod("ExitAsync", Private)!.Invoke(window, [false])!;
                        else app.Exit();
                    }
                };
                timer.Start();
            });
        } catch (Exception error) { WriteFailure(error); }
    }
    private static void CheckPreviewDisplay(NS2Pro.App.MainWindow window)
    {
        if (!Environment.GetCommandLineArgs().Contains("--secondary-display")) return;
        var appWindow = window.AppWindow;
        var display = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        var bounds = display.OuterBounds;
        var pos = appWindow.Position;
        var size = appWindow.Size;
        if (display.IsPrimary || pos.X < bounds.X || pos.Y < bounds.Y ||
            pos.X + size.Width > bounds.X + bounds.Width || pos.Y + size.Height > bounds.Y + bounds.Height)
            throw new Exception("Preview is outside the secondary display");
        Passed.Add($"Secondary display verified at ({pos.X},{pos.Y}), {size.Width} x {size.Height}");
    }

    // Explicit opt-in. Only capture this test's window, even if the saved preference is a whole display.
    private static async Task CheckWindowScreenshot(NS2Pro.App.MainWindow window, NS2Pro.App.Services.AppSettings settings)
    {
        var original = settings.Screenshots;
        string folder = Path.Combine(AppContext.BaseDirectory, "截图验证", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try {
            settings.Screenshots = new() { Sound = false, Folder = folder, WholeMonitor = true, Enabled = false };
            await Task.Delay(120);
            var card = Field<FrameworkElement>(window, "screenshotCard");
            card.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            await Task.Delay(250);
            var button = Field<Microsoft.UI.Xaml.Controls.Button>(window, "testScreenshot");
            await InvokeAsync(button);
            for (int i = 0; i < 180 && !button.IsEnabled; i++) await Task.Delay(50);
            var status = Field<Microsoft.UI.Xaml.Controls.TextBlock>(window, "screenshotStatus");
            if (!button.IsEnabled || !status.Text.StartsWith("已保存 ")) throw new Exception("Screenshot: " + status.Text);
            var png = Directory.EnumerateFiles(folder,"*.png").Single();
            using var input = File.OpenRead(png);
            using var stream = input.AsRandomAccessStream();
            var image = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            if (image.PixelWidth < 300 || image.PixelHeight < 250 ||
                image.PixelWidth > window.AppWindow.Size.Width || image.PixelHeight > window.AppWindow.Size.Height)
                throw new Exception("Screenshot dimensions differ from window");
            var pixels = (await image.GetPixelDataAsync()).DetachPixelData();
            if (pixels.Where((_, index) => index % 4 == 0).Distinct().Take(8).Count() < 8)
                throw new Exception("Blank screenshot");
            Passed.Add($"Windows Graphics Capture: own window PNG {image.PixelWidth}×{image.PixelHeight} in a custom directory");
        } finally { settings.Screenshots = original; }
    }

    private static void WriteReport(string? error = null) =>
        File.WriteAllText(Report, JsonSerializer.Serialize(new TestReport(Passed, error), ReportContext.Default.TestReport));
    private static void WriteFailure(Exception error) { WriteReport(error.ToString()); Environment.ExitCode = 1; }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject item)
    {
        yield return item;
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(item); i++)
            foreach (var child in Descendants(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(item, i))) yield return child;
    }
    private static async Task Capture(FrameworkElement element, string name)
    {
        await Task.Delay(100);
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var buffer = await bitmap.GetPixelsAsync();
        var bytes = new byte[buffer.Length];
        using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer)) reader.ReadBytes(bytes);
        var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(AppContext.BaseDirectory);
        var file = await folder.CreateFileAsync(name, Windows.Storage.CreationCollisionOption.ReplaceExisting);
        using var stream = await file.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite);
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, bytes);
        await encoder.FlushAsync();
    }
}
