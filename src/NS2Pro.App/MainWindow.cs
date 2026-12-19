using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NS2Pro.App.Controls;
using NS2Pro.App.Services;
using NS2Pro.Core;
using System.Diagnostics;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;

namespace NS2Pro.App;

public sealed partial class MainWindow : Window
{
    private static readonly string AppVersion = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
    private readonly AppSettings settings = AppSettings.Load();
    private readonly EnhancementService enhancement = new(HapticEnvironmentProbe.VerifyAsync);
    private readonly ControllerService controller;
    private readonly NavigationView navigation = new();
    private StackPanel page = new() { Spacing = 22 };
    // WinUI overlays scrollbars on content; reserve a gutter beyond the cards.
    private readonly ScrollViewer pageScroll = new() {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Padding = new(0, 0, 24, 0)
    };
    private readonly TextBlock title = Text("连接总览", 28, true);
    private readonly TextBlock subtitle = Text("连接 PC，随时回到主机。", 13, false, AppPalette.Muted);
    private LiveControls live = new();
    private readonly Grid pageHost = new();
    private readonly Dictionary<string, CachedPage> cachedPages = new();
    private StackPanel? pageError;
    private bool pageFailed;
    private TextBlock statusText => live.statusText;
    private TextBlock addressText => live.addressText;
    private TextBlock hzText => live.hzText;
    private TextBlock batteryText => live.batteryText;
    private ControllerFaceView controllerView => live.controllerView;
    private StickPlot leftPlot => live.leftPlot;
    private StickPlot rightPlot => live.rightPlot;
    private TextBlock leftValues => live.leftValues;
    private TextBlock rightValues => live.rightValues;
    private TextBlock leftOutput => live.leftOutput;
    private TextBlock rightOutput => live.rightOutput;
    private TextBlock leftOffset => live.leftOffset;
    private TextBlock rightOffset => live.rightOffset;
    private ProgressBar leftTrigger => live.leftTrigger;
    private ProgressBar rightTrigger => live.rightTrigger;
    private TextBox logBox => live.logBox;
    private Button connectButton => live.connectButton;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private TrayIcon? tray;
    private PowerNotifications? powerNotifications;
    private bool exiting, exitAllowed;
    private string selectedPage = "overview";
    private readonly Queue<string> logLines = new();
    private TextBox? addressEditor;
    private bool addressDirty, updatingAddress;
    private GameOutputMode CurrentOutputMode => controller.Presentation.Mode;
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly InfoBar saveWarning = new() { Severity = InfoBarSeverity.Warning, Visibility = Visibility.Collapsed,
        Title = "设置未保存", Margin = new(0, 6, 24, 0) };

    public MainWindow()
    {
        var arguments = Environment.GetCommandLineArgs();
        if (!AppSettings.IsPreview && arguments.Contains("--joy-pair")) settings.Grip = ControllerGrip.JoyPair;
        var ui = DispatcherQueue;
        screenshots = new(result => ui.TryEnqueue(() => ReportScreenshot(result)));
        controller = new(settings, enhancement, OpenBluetoothDeviceAsync, ScreenshotKeyEnabled, OnScreenshotKey);
        screenshots.Start(settings.Screenshots.Enabled && !AppSettings.IsPreview);
        Title = App.WindowTitle;
        ExtendsContentIntoTitleBar = true;
        if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported()) SystemBackdrop = new MicaBackdrop();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        try { powerNotifications = new(hwnd, controller.SetSystemSuspended); }
        catch (Exception error) { AppLog.Write("warn", error.Message); }
        bool secondary = arguments.Contains("--secondary-display");
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        if (secondary) {
            // The WinRT vector view supports indexing but not IEnumerable on all runtimes.
            var areas = DisplayArea.FindAll();
            for (int i = 0; i < areas.Count; i++) {
                var area = areas[i];
                if (!area.IsPrimary) { display = area; break; }
            }
            if (display.IsPrimary && AppSettings.IsPreview) throw new InvalidOperationException("未找到副屏，已取消预览。");
            secondary = !display.IsPrimary;
        }
        // Position the hidden window before measuring DPI or activating it.
        var workArea = secondary ? display.OuterBounds : display.WorkArea;
        if (secondary) AppWindow.MoveAndResize(new RectInt32(workArea.X + 10, workArea.Y + 10, 400, 300));
        double scale = Math.Max(1, NativeMethods.GetDpiForWindow(hwnd) / 96.0);
        AppWindow.Resize(new SizeInt32(Math.Min((int)(1200 * scale), workArea.Width - (int)(40 * scale)), Math.Min((int)(870 * scale), workArea.Height - (int)(40 * scale))));
        AppWindow.Move(new PointInt32(workArea.X + (workArea.Width - AppWindow.Size.Width) / 2, workArea.Y + (workArea.Height - AppWindow.Size.Height) / 2));
        if (secondary && AppSettings.IsPreview && DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).IsPrimary)
            throw new InvalidOperationException("无法将预览窗口移至副屏。");
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "App.ico"));
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        var root = new Grid { RequestedTheme = ElementTheme.Light, Background = Brush(AppPalette.Page) };
        root.RowDefinitions.Add(new() { Height = new(44) });
        root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        var titlebar = new Grid { Margin = new(20, 0, 150, 0) };
        var appName = Text(AppIdentity.DisplayName, 12, true, "565656");
        appName.VerticalAlignment = VerticalAlignment.Center;
        titlebar.Children.Add(appName); root.Children.Add(titlebar); SetTitleBar(titlebar);
        navigation.PaneDisplayMode = NavigationViewPaneDisplayMode.Left;
        navigation.OpenPaneLength = 205;
        navigation.IsPaneOpen = true;
        navigation.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
        navigation.IsPaneToggleButtonVisible = false;
        navigation.IsSettingsVisible = false;
        navigation.IsTitleBarAutoPaddingEnabled = false;
        var brand = Brand(); navigation.PaneHeader = brand;
        ConfigureSidebarFooter();
        AddNavigation("连接总览", "overview", "\uE701");
        AddNavigation("手柄测试", "test", "\uE7FC");
        AddNavigation("按键映射", "mapping", "\uE8AB");
        AddNavigation("设置与诊断", "settings", "\uE713");
        navigation.SelectionChanged += (_, args) => {
            if (args.SelectedItem is NavigationViewItem item) {
                selectedPage = (string)item.Tag;
                TryBuildPage();
            }
        };
        var scroll = pageScroll;
        scroll.Content = pageHost;
        var content = new Grid { Margin = new(26, 13, 4, 24) };
        content.RowDefinitions.Add(new() { Height = GridLength.Auto }); content.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        statusPill.Child = badge;
        var titles = new StackPanel { Spacing = 3, Children = { title, subtitle } };
        var heading = new StackPanel { Margin = new(0, 0, 0, 14), Children = {
            ConnectionRow(titles, statusPill), saveWarning } };
        statusPill.Margin = new(0, 0, 24, 0);
        saveWarning.Closed += (_, _) => saveWarning.Visibility = Visibility.Collapsed;
        if (settings.LoadWarning is { } warning) ShowSaveWarning(new IOException(warning));
        CreateUpdateNotice();
        root.SizeChanged += (_, e) => UpdateSidebar(brand, e.NewSize.Width < 750);
        content.Children.Add(heading); Grid.SetRow(scroll, 1); content.Children.Add(scroll);
        navigation.Content = content; Grid.SetRow(navigation, 1); root.Children.Add(navigation); Content = root;
        controller.AddressSaveFailed += error => DispatcherQueue.TryEnqueue(() => ShowSaveWarning(error));
        controller.Changed += _ => DispatcherQueue.TryEnqueue(() => UpdateStatus(controller.Info));
        AppLog.LineWritten += LogWritten;
        try {
            if (File.Exists(AppLog.FilePath)) foreach (var line in File.ReadLines(AppLog.FilePath).TakeLast(30)) logLines.Enqueue(line);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            logLines.Enqueue("暂时无法读取历史日志。" + error.Message);
        }
        saveTimer.Tick += (_, _) => SaveSettings();
        timer.Tick += (_, _) => {
            if (!IsVisibleForUpdates) { timer.Stop(); return; }
            UpdateLiveInput();
        };
        VisibilityChanged += (_, _) => UpdateRefreshRate();
        Activated += (_, args) => {
            if (args.WindowActivationState == WindowActivationState.Deactivated) rearEditor?.Cancel();
        };
        AppWindow.Changed += (_, args) => {
            if (args.DidPresenterChange || args.DidVisibilityChange || args.DidSizeChange) UpdateRefreshRate();
        };
        AppWindow.Closing += async (_, args) => {
            if (exitAllowed) return;
            args.Cancel = true;
            if (settings.CloseToTray && tray is not null) NativeMethods.ShowWindow(hwnd, 0);
            else await ExitAsync();
        };
        Closed += (_, _) => { screenshots.Dispose(); updateCancellation.Cancel(); timer.Stop(); foreach (var cached in cachedPages.Values) cached.Live.Model?.Dispose(); powerNotifications?.Dispose(); tray?.Dispose(); AppLog.LineWritten -= LogWritten; };
        try { tray = new(hwnd, () => DispatcherQueue.TryEnqueue(() => { NativeMethods.ShowExisting(hwnd); Activate(); }),
            () => DispatcherQueue.TryEnqueue(async () => await ExitAsync()),
            () => DispatcherQueue.TryEnqueue(async () => await SetTrayConnectionAsync(true)),
            () => DispatcherQueue.TryEnqueue(async () => await SetTrayConnectionAsync(false))); }
        catch (Exception error) { AppLog.Write("warn", error.Message); }
        bool initialized = false;
        root.Loaded += (_, _) => {
            if (initialized) return;
            initialized = true;
            bool showGuide = AppSettings.IsPreview || settings.ShouldShowConnectionGuide;
            if (showGuide && !AppSettings.IsPreview && !settings.HasSeenConnectionGuide) {
                settings.HasSeenConnectionGuide = true; SaveSettings();
            }
            SelectPage(showGuide ? "setup" : "overview");
            tray?.Update(controller.Presentation, settings.Grip == ControllerGrip.JoyPair);
            AppLog.Write("info", $"{AppIdentity.DisplayName} v{AppVersion} 已启动 · WinUI 3");
            AppLog.Write("info", "运行位置：" + AppContext.BaseDirectory);
            if (settings.AutoStartConnection && !AppSettings.IsPreview) _ = SetTrayConnectionAsync(true);
            _ = CheckUpdatesAsync();
        };
    }

    private void AddNavigation(string label, string tag, string glyph) => navigation.MenuItems.Add(new NavigationViewItem {
        Content = label, Tag = tag, Icon = new FontIcon { Glyph = glyph, FontFamily = new("Segoe Fluent Icons") }, Margin = new(8, 3, 8, 3) });
    private static StackPanel Brand() => new() { Margin = new(20, 16, 0, 24), Spacing = 6,
        Children = { new Image { Width = 42, Height = 42, HorizontalAlignment = HorizontalAlignment.Left,
            Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "App.png"))) },
            Text(AppIdentity.DisplayName, 18, true), Text("主机与电脑，自在切换", 11, false, AppPalette.Muted) } };

    // Each page owns its visual tree for its entire lifetime. Never reparent focused buttons,
    // status elements, or a live preview while WinUI is processing navigation/focus events.
    private sealed class LiveControls
    {
        public Grid? metrics, deviceLine;
        public ComboBox? gripSelector;
        public TextBlock? modelTitle, rateTitle, pairPower;
        public FrameworkElement? proPower;
        public FrameworkElement? pairHint;
        public HyperlinkButton? dismissTip;
        public bool tipDismissed;
        public Button? openTest, sync, xboxRecovery, retry;
        private TextBlock? _mappingExample;
        public TextBlock mappingExample => _mappingExample ??= Text("", 12, false, AppPalette.Muted);
        private TextBlock? _deadzonePreview;
        public TextBlock deadzonePreview => _deadzonePreview ??= Text("", 13);
        private TextBlock? _statusText;
        public TextBlock statusText => _statusText ??= Text("", 14);
        private TextBlock? _connectionHint;
        public TextBlock connectionHint => _connectionHint ??= Text("先点击连接，再长按手柄顶部的 SYNC 小键。", 13, false, AppPalette.Muted);
        public readonly TextBlock addressText = Text("蓝牙 LE · 保留 NS2 配对", 12, false, AppPalette.Muted);
        public readonly TextBlock hzText = Text("—", 26, true);
        private TextBlock? _forwardingText;
        public TextBlock forwardingText => _forwardingText ??= Text("—", 26, true);
        public readonly TextBlock batteryText = Text("—", 26, true);
        private BatteryIcon? battery;
        public BatteryIcon batteryIcon => battery ??= new();
        public readonly TextBlock batteryState = new() { FontSize = 12, Foreground = Brush(AppPalette.Muted), Visibility = Visibility.Collapsed };
        public readonly TextBlock outputStatus = Text("", 14, true);
        public ControllerFaceView? Model;
        public ControllerFaceView controllerView => Model ??= new();
        private StickPlot? left, right;
        public StickPlot leftPlot => left ??= new();
        public StickPlot rightPlot => right ??= new();
        public void ClearTrails() { left?.Clear(); right?.Clear(); }
        private TextBlock? _leftValues;
        public TextBlock leftValues => _leftValues ??= Text("X  —    Y  —", 12);
        private TextBlock? _rightValues;
        public TextBlock rightValues => _rightValues ??= Text("X  —    Y  —", 12);
        private TextBlock? _leftOutput;
        public TextBlock leftOutput => _leftOutput ??= Text("输出  — / —", 11, false, AppPalette.Muted);
        private TextBlock? _rightOutput;
        public TextBlock rightOutput => _rightOutput ??= Text("输出  — / —", 11, false, AppPalette.Muted);
        private TextBlock? _leftOffset;
        public TextBlock leftOffset => _leftOffset ??= Text("中心偏移  —", 11, false, AppPalette.Muted);
        private TextBlock? _rightOffset;
        public TextBlock rightOffset => _rightOffset ??= Text("中心偏移  —", 11, false, AppPalette.Muted);
        private ProgressBar? _leftTrigger;
        public ProgressBar leftTrigger => _leftTrigger ??= new() { Maximum = 255, Height = 6, Value = 0 };
        private ProgressBar? _rightTrigger;
        public ProgressBar rightTrigger => _rightTrigger ??= new() { Maximum = 255, Height = 6, Value = 0 };
        private TextBlock? _leftTriggerState;
        public TextBlock leftTriggerState => _leftTriggerState ??= Text("等待输入", 12, false, AppPalette.Muted);
        private TextBlock? _rightTriggerState;
        public TextBlock rightTriggerState => _rightTriggerState ??= Text("等待输入", 12, false, AppPalette.Muted);
        private TextBox? log;
        public TextBox logBox => log ??= new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 190, MaxHeight = 260, FontFamily = new("Cascadia Mono"), FontSize = 11 };
        public readonly Button connectButton = new() { Content = "连接手柄", HorizontalAlignment = HorizontalAlignment.Stretch, Height = 44 };
        public readonly Dictionary<ButtonLayout, RadioButton> layoutOptions = new();
        public readonly Dictionary<ButtonLayout, (Border Surface, TextBlock Example, Border Output)> layoutCards = new();
        public Action<GameOutputMode>? renderLayout;
        public GameOutputMode? layoutMode;
        private TextBlock? _gameModeHelp;
        public TextBlock gameModeHelp => _gameModeHelp ??= Text("选择游戏识别的手柄类型。", 12, false, AppPalette.Muted);
        public Border? enhancedUsageNotice;
        public StackPanel? enhancedActions;
        public HyperlinkButton? motionEntry, audioRefreshEntry;
    }
    private sealed record CachedPage(StackPanel Content, LiveControls Live, string Title, string Subtitle);
    private void WireLiveControls()
    {
        connectButton.HorizontalAlignment = HorizontalAlignment.Left; connectButton.Height = 40;
        connectButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        connectButton.Click += async (_, _) => await ToggleConnectionAsync();
    }
    private void TryBuildPage()
    {
        try { BuildPage(); }
        catch (Exception error) {
            pageFailed = true;
            AppLog.Write("error", "构建页面 " + selectedPage + ": " + error);
            foreach (var cached in cachedPages.Values) cached.Content.Visibility = Visibility.Collapsed;
            if (pageError is not null) pageHost.Children.Remove(pageError);
            var retry = new Button { Content = "重新打开此页", HorizontalAlignment = HorizontalAlignment.Left };
            retry.Click += (_, _) => TryBuildPage();
            pageError = new StackPanel { Spacing = 14, Children = {
                Text("此页面暂时无法显示", 20, true),
                Text("后台连接继续运行。可以重试此页，或切换到其他页面。", 13), retry } };
            pageHost.Children.Add(pageError);
        }
    }
    private void BuildPage()
    {
        if (selectedPage != "mapping") rearEditor?.Cancel();
        pageFailed = false;
        if (pageError is not null) { pageHost.Children.Remove(pageError); pageError = null; }
        if (cachedPages.TryGetValue(selectedPage, out var cached)) {
            page = cached.Content; live = cached.Live; title.Text = cached.Title; subtitle.Text = cached.Subtitle;
        } else {
            page = new StackPanel { Spacing = selectedPage is "overview" or "test" ? 14 : 20 }; live = new LiveControls();
            if (selectedPage is "overview" or "test") WireLiveControls();
            switch (selectedPage) {
                case "setup": BuildSetupPage(); break;
                case "test": BuildTestPage(); break;
                case "mapping": BuildMappingPage(); break;
                case "settings": BuildSettingsPage(); break;
                default: BuildOverview(); break;
            }
            cachedPages.Add(selectedPage, new(page, live, title.Text, subtitle.Text));
            pageHost.Children.Add(page);
        }
        foreach (var entry in cachedPages) entry.Value.Content.Visibility = entry.Key == selectedPage ? Visibility.Visible : Visibility.Collapsed;
        if (selectedPage == "settings") { logBox.Text = string.Join(Environment.NewLine, logLines); RefreshAddressEditor(); }
        if (selectedPage == "setup") _ = connectionGuide!.RefreshEnvironmentAsync();
        subtitle.Visibility = subtitle.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateMappingSummary();
        UpdateStatus(controller.Info); UpdateLiveInput();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => pageScroll.ChangeView(null, 0, null, true));
    }

    private async Task OpenXboxRecoveryAsync()
    {
        if (exiting || !controller.Info.CanStart || !controller.Presentation.NeedsXboxDriver) return;
        bool install = controller.Info.Remedy == ConnectionRemedy.Driver;
        if (selectedPage == "setup") await connectionGuide!.RefreshEnvironmentAsync();
        else SelectPage("setup");
        if (install) await connectionGuide!.InstallDriverAsync();
    }

    private async Task ToggleConnectionAsync()
    {
        try {
            var info = controller.Info;
            if (info.CanStop) { await controller.StopAsync(); return; }
            if (!info.CanStart) return;
            if (controller.Presentation.RequiresSetup) { OpenOutputSettings(); return; }
            switch (info.Remedy) {
                case ConnectionRemedy.Bluetooth:
                    SelectPage("setup");
                    await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:bluetooth")); break;
                case ConnectionRemedy.Driver:
                case ConnectionRemedy.Restart:
                    await OpenXboxRecoveryAsync(); break;
                case ConnectionRemedy.Diagnostics:
                    SelectPage("settings");
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                        () => diagnosticsCard?.StartBringIntoView());
                    break;
                case ConnectionRemedy.Enhancement: OpenOutputSettings(); break;
                default: await BeginConnectionAsync(); break;
            }
        } catch (Exception error) { await ShowInfoAsync("连接操作未完成", error.Message); }
    }
    private async Task ReplaceControllerAsync()
    {
        if (exiting || ComponentsBusy) return;
        try {
            await controller.StopAsync();
            if (!exiting && !ComponentsBusy) await controller.StartAsync(replaceController: true);
        } catch (Exception error) { await ShowInfoAsync("更换手柄未完成", error.Message); }
    }
    private bool ComponentsBusy => installingUpdate || PrerequisiteService.Installing || enhancement.Status.Busy || preparingEnhancement || changingBackendSettings;
    private async Task BeginConnectionAsync()
    {
        if (exiting || !controller.Info.CanStart) return;
        if (ComponentsBusy) { await ShowInfoAsync("正在准备组件", "请等待检测或安装完成，再连接手柄。"); return; }
        await controller.StartAsync();
    }
    private async Task SetTrayConnectionAsync(bool connect)
    {
        if (exiting || installingUpdate) return;
        try {
            if (connect && (controller.Info.Remedy != ConnectionRemedy.None || controller.Presentation.RequiresSetup)) {
                NativeMethods.ShowExisting(WinRT.Interop.WindowNative.GetWindowHandle(this)); Activate();
                await ToggleConnectionAsync();
            } else if (connect) await BeginConnectionAsync();
            else await controller.StopAsync();
        } catch (Exception error) {
            NativeMethods.ShowExisting(WinRT.Interop.WindowNative.GetWindowHandle(this)); Activate();
            await ShowInfoAsync("连接操作未完成", error.Message);
        }
    }
    private bool IsVisibleForUpdates => AppWindow.IsVisible &&
        AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    private void UpdateRefreshRate()
    {
        if (exiting || pageFailed || !IsVisibleForUpdates) rearEditor?.Cancel();
        if (exiting || pageFailed || !IsVisibleForUpdates || !cachedPages.ContainsKey(selectedPage)) { timer.Stop(); return; }
        bool fast = selectedPage is "test" or "overview" && controller.Info.HasLink;
        var interval = TimeSpan.FromMilliseconds(fast ? 33 : selectedPage == "mapping" && controller.Info.HasLink ? 100 : 300);
        if (timer.Interval != interval) timer.Interval = interval;
        if (!timer.IsEnabled) {
            UpdateStatusForPage(controller.Presentation);
            UpdateLiveInput(); timer.Start();
        }
    }

    private void UpdateStatus(ConnectionInfo info)
    {
        tray?.Update(controller.Presentation, settings.Grip == ControllerGrip.JoyPair);
        if (!info.HasLink && cachedPages.TryGetValue("test", out var test)) test.Live.ClearTrails();
        bool refreshing = timer.IsEnabled;
        UpdateRefreshRate();
        if (refreshing && timer.IsEnabled) UpdateStatusForPage(controller.Presentation);
    }

    private ConnectionPhase? displayedPhase;
    private void UpdateStatusForPage(ConnectionPresentation state)
    {
        var info = state.Info;
        if (displayedPhase != info.Phase) {
            displayedPhase = info.Phase;
            badge.Text = (state.Connected ? "✓   " : "●   ") + state.PhaseLabel;
            bool attention = info.Phase is ConnectionPhase.Error or ConnectionPhase.WaitingForInput;
            badge.Foreground = Brush(state.Connected ? "146C48" : attention ? "925617" : "595F66");
            statusPill.Background = Brush(state.Connected ? "E3F4EB" : attention ? "FFF0DA" : "EDEEF0");
        }
        if (live.gripSelector is { } selector) {
            selector.SelectedIndex = (int)settings.Grip;
            selector.IsEnabled = info.CanStart && !ComponentsBusy;
        }
        live.Model?.ShowGrip(settings.Grip);
        if (live.modelTitle is { } modelTitle) modelTitle.Text = settings.Grip.Name();
        if (selectedPage == "setup") { connectionGuide?.Update(); return; }
        if (selectedPage == "settings") { RefreshAddressEditor(); UpdateEnhancementUi(); UpdateMotionOptions(); return; }
        if (live.layoutMode != state.Mode && live.renderLayout is not null) UpdateMappingSummary();
        live.mappingExample.Text = MappingExample();
        if (selectedPage == "mapping") {
            bool pair = settings.Grip == ControllerGrip.JoyPair;
            if (rearEditor is not null) rearEditor.View.Visibility = pair ? Visibility.Collapsed : Visibility.Visible;
            if (live.pairHint is not null) live.pairHint.Visibility = pair ? Visibility.Visible : Visibility.Collapsed;
            rearEditor?.Refresh();
            return;
        }
        connectButton.Content = state.PrimaryAction;
        connectButton.IsEnabled = info.CanStop || info.CanStart && !ComponentsBusy;
        if (selectedPage == "overview") UpdateOverview(state);
        else UpdateTestStatus(state);
    }

    private void UpdateLiveInput()
    {
        if (pageFailed || !cachedPages.ContainsKey(selectedPage)) return;
        var input = controller.Input;
        switch (selectedPage) {
            case "settings": UpdateEnhancementUi(); UpdateMotionOptions(); return;
            case "setup": connectionGuide?.Update(); return;
            case "mapping": rearEditor?.ShowPress(input); UpdateDeadzonePreview(input); return;
        }
        if (controller.Info.CanStart) connectButton.IsEnabled = !ComponentsBusy;
        if (selectedPage == "overview") { controllerView.Update(input); UpdateBattery(input); }
        else UpdateTestInput(input);
    }

    private void ChangeLayout(ButtonLayout layout)
    {
        var mode = CurrentOutputMode;
        if (mode == GameOutputMode.Switch2Pro || settings.LayoutFor(mode) == layout) return;
        if (mode == GameOutputMode.DualSenseExperimental) settings.PlayStationLayout = layout;
        else settings.Layout = layout;
        SaveSettings(); UpdateMappingSummary();
        AppLog.Write("info", mode.Name() + " · " + mode.LayoutName(layout) + " 布局");
    }
    private void ScheduleSave() { saveTimer.Stop(); saveTimer.Start(); }
    private void SaveSettings()
    {
        saveTimer.Stop();
        try { settings.Save(); ClearSaveWarning(); }
        catch (Exception error) { ShowSaveWarning(error); }
    }

    private void ClearSaveWarning() { saveWarning.IsOpen = false; saveWarning.Visibility = Visibility.Collapsed; }
    private void ShowSaveWarning(Exception error)
    {
        saveWarning.Message = settings.LoadWarning ?? "本次更改可能仅在当前会话有效，请检查设置文件权限后重试。";
        saveWarning.Visibility = Visibility.Visible; saveWarning.IsOpen = true;
        AppLog.Write("error", "保存设置失败：" + error.Message);
    }
    private void SelectPage(string tag) => navigation.SelectedItem = navigation.MenuItems.Concat(navigation.FooterMenuItems)
        .OfType<NavigationViewItem>().First(x => Equals(x.Tag, tag));
    private void LogWritten(string line) => DispatcherQueue.TryEnqueue(() => { logLines.Enqueue(line); while (logLines.Count > 80) logLines.Dequeue(); if (selectedPage == "settings") logBox.Text = string.Join(Environment.NewLine, logLines); });
    private readonly SemaphoreSlim dialogLock = new(1, 1);
    private ContentDialog? activeDialog;

    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        // Tray actions may report errors while a confirmation is already open.
        await dialogLock.WaitAsync();
        try {
            if (exiting || Content is not FrameworkElement { XamlRoot: { } root }) return ContentDialogResult.None;
            dialog.XamlRoot = root;
            activeDialog = dialog;
            return await dialog.ShowAsync();
        } catch (Exception error) {
            if (!exiting) AppLog.Write("warn", "无法显示对话框：" + error.Message);
            return ContentDialogResult.None;
        } finally {
            activeDialog = null;
            dialogLock.Release();
        }
    }

    private Task ShowInfoAsync(string heading, string description) => ShowDialogAsync(new ContentDialog { Title = heading,
        Content = description.Contains("SYNC", StringComparison.OrdinalIgnoreCase) ? (object)SyncHint.ForText(Text(description)) : description,
        CloseButtonText = "知道了" });
    private async Task ExitAsync(bool forUpdate = false)
    {
        if (exiting || (installingUpdate && !forUpdate)) return;
        if (enhancement.Status.Phase == EnhancementPhase.InstallingDriver || PrerequisiteService.Installing) {
            if (PrerequisiteService.Installing) SelectPage("setup"); else OpenOutputSettings();
            await ShowInfoAsync("驱动正在安装", "请等待官方安装器完成后再退出，以便确认安装结果。电脑不会自动重启。"); return;
        }
        if (saveTimer.IsEnabled) SaveSettings();
        exiting = true;
        if (!forUpdate) download?.Cancel();
        rearEditor?.Cancel();
        try { activeDialog?.Hide(); enhancement.Cancel(); await controller.StopAsync(); await enhancement.DisposeAsync(); timer.Stop(); tray?.Dispose(); exitAllowed = true; Close(); }
        catch (Exception error) {
            exiting = exitAllowed = false;
            NativeMethods.ShowExisting(WinRT.Interop.WindowNative.GetWindowHandle(this)); Activate();
            AppLog.Write("error", "退出未完成：" + error);
            await ShowInfoAsync("退出未完成", error.Message);
        }
    }

    private static Border Metric(TextBlock heading, FrameworkElement value) =>
        Card(new StackPanel { Spacing = 10, Children = { heading, value } }, 14);
    private static Border StickCard(string label, StickPlot plot, TextBlock values, TextBlock output, TextBlock offset) => Card(new StackPanel { Spacing = 8, Children = { Text(label, 15, true), plot, values, output, offset } }, 20);
    private static Border TriggerCard(string label, ProgressBar bar, TextBlock state) => Card(new StackPanel { Spacing = 12, Children = { Text(label, 13, true), bar, state } }, 20);
    private static Grid Columns(FrameworkElement first, FrameworkElement second, double a, double b, FrameworkElement? third = null)
    {
        var grid = new Grid { ColumnSpacing = 18 };
        grid.ColumnDefinitions.Add(new() { Width = new(a, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new() { Width = new(b, GridUnitType.Star) });
        grid.Children.Add(first); Grid.SetColumn(second, 1); grid.Children.Add(second);
        if (third is not null) { grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); Grid.SetColumn(third, 2); grid.Children.Add(third); }
        bool? stacked = null;
        grid.SizeChanged += (_, args) => {
            bool narrow = args.NewSize.Width < 680;
            if (stacked == narrow) return;
            stacked = narrow;
            grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
            var children = third is null ? new[] { first, second } : new[] { first, second, third };
            if (narrow) {
                grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); grid.RowSpacing = 18;
                for (int i = 0; i < children.Length; i++) {
                    grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); Grid.SetColumn(children[i], 0); Grid.SetRow(children[i], i);
                }
            } else {
                grid.RowSpacing = 0;
                foreach (double width in third is null ? new[] { a, b } : new[] { a, b, 1.0 }) grid.ColumnDefinitions.Add(new() { Width = new(width, GridUnitType.Star) });
                for (int i = 0; i < children.Length; i++) { Grid.SetColumn(children[i], i); Grid.SetRow(children[i], 0); }
            }
        };
        return grid;
    }
    private static Border Card(UIElement child, double padding) => new() { Background = Brush("FFFFFF"), BorderBrush = Brush(AppPalette.Border), BorderThickness = new(1), CornerRadius = new(16), Padding = new(padding), Child = child };
    private static TextBlock Text(string text, double size = 14, bool bold = false, string color = AppPalette.Text) => new() {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Brush(color), FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
    private static SolidColorBrush Brush(string hex) => new(ColorHelper.FromArgb(255, Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16)));
}
