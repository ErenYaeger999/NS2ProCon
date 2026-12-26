using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NS2Pro.Core;
using NS2Pro.App.Services;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private bool UsesViiper => settings.RequestedOutput != GameOutputMode.Xbox;
    private Border? psUsage;
    private TextBlock? backendRequirements;
    private bool preparingEnhancement, changingBackendSettings, updatingBackendOptions;
    private Grid? gameMode;
    private Button? modeConnection;
    private bool syncingSelector;
    private readonly Dictionary<GameOutputMode, (RadioButton Choice, Border Surface)> modeOptions = new();
    private StackPanel? enhancementPanel;
    private TextBlock? enhancementMessage, enhancementDetail, enhancementGuide, modeHint, installHint, backendManagementHint;
    private Expander? enhancementIssue;
    private Button? enhancementAction, enhancementCancel, useXbox, recheckEnhancement;
    private ProgressBar? enhancementProgress;
    private ToggleSwitch? automaticBackend;
    private NumberBox? backendPort;
    private EnhancementStatus? lastEnhancementStatus;
    private (ConnectionPhase, ConnectionRemedy, GameOutputMode?, GameOutputMode, string?, bool, bool, bool) lastEnhancementView;

    private static Border EnhancedUsageNotice(bool compact)
    {
        var content = new StackPanel { Spacing = compact ? 8 : 14 };
        void AddTip(string glyph, string heading, string message)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new() { Width = new(18) });
            row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 15, Foreground = Brush(AppPalette.Muted),
                VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 2, 0, 0) });
            var copy = new StackPanel { Spacing = 4, Children = { Text(heading, 12, true), Text(message, 12, false, AppPalette.Muted) } };
            Grid.SetColumn(copy, 1); row.Children.Add(copy); content.Children.Add(row);
        }
        if (compact) {
            content.Children.Add(Text("使用 PlayStation DualSense 时，游戏可能显示 PS 图标。按键布局只改变键位对应关系。", 12, false, AppPalette.Muted));
        } else {
            AddTip("\uE7FC", "游戏内按键图标",
                "游戏可能显示 PS 图标。如果游戏支持提示样式，可在游戏内选择 ABXY。");
        }
        return new Border { Background = Brush(AppPalette.Page), BorderBrush = Brush(AppPalette.Border),
            BorderThickness = new(1), CornerRadius = new(10), Padding = new(compact ? 10 : 16), Child = content };
    }

    private Grid OutputSelector()
    {
        modeOptions.Clear();
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 8 };
        foreach (var (mode, caption) in new[] {
            (GameOutputMode.Xbox, "通用兼容 · 推荐"),
            (GameOutputMode.DualSenseExperimental, "PS 触觉转 HD 震动 · 实验"),
            (GameOutputMode.Switch2Pro, "原生键位与 HD 震动 · 实验")
        }) {
            var option = new RadioButton {
                GroupName = "GameOutput", HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new(6, 6, 0, 6),
                IsChecked = mode == settings.RequestedOutput, Tag = mode,
                Content = new StackPanel { Spacing = 3, Children = {
                    Text(mode.Name(), 14, true), Text(caption, 12, false, AppPalette.Muted)
                } }
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(option, mode.Name() + "，" + caption);
            var surface = new Border { Child = option, CornerRadius = new(10), Padding = new(12, 6, 8, 6), BorderThickness = new(1) };
            modeOptions.Add(mode, (option, surface));
            option.Checked += async (_, _) => {
                if (!syncingSelector && settings.RequestedOutput != mode) await SelectGameModeAsync(mode);
            };
            surface.Tapped += (_, _) => { if (option.IsEnabled) option.IsChecked = true; };
            grid.Children.Add(surface);
        }
        void Arrange(bool stacked)
        {
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (int i = 0; i < grid.Children.Count; i++) {
                if (stacked) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                else grid.ColumnDefinitions.Add(new());
                Grid.SetColumn((FrameworkElement)grid.Children[i], stacked ? 0 : i);
                Grid.SetRow((FrameworkElement)grid.Children[i], stacked ? i : 0);
            }
        }
        Arrange(false);
        grid.SizeChanged += (_, e) => {
            bool narrow = e.NewSize.Width < 650;
            if (narrow != (grid.RowDefinitions.Count > 0)) Arrange(narrow);
        };
        return grid;
    }

    private void SyncOutputSelector(GameOutputMode displayed, bool enabled)
    {
        syncingSelector = true;
        try {
            foreach (var (mode, item) in modeOptions) {
                bool selected = mode == displayed;
                item.Choice.IsEnabled = enabled;
                item.Choice.IsChecked = selected;
                item.Surface.BorderBrush = Brush(selected ? AppPalette.Accent : AppPalette.Border);
                item.Surface.Background = Brush(selected ? AppPalette.Soft : "FFFFFF");
            }
        } finally { syncingSelector = false; }
    }

    private async Task ConnectFromSettingsAsync()
    {
        if (exiting) return;
        var info = controller.Info;
        if (!info.CanStop && (!info.CanStart || ComponentsBusy)) return;
        // Only a new connection needs the SYNC prompt. Stay here after stopping.
        if (info.CanStart && info.Remedy == ConnectionRemedy.None) SelectPage("overview");
        await ToggleConnectionAsync();
    }

    private UIElement OutputSettingsCard()
    {
        var title = Text("游戏识别的手柄", 17, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        modeConnection = new Button { Height = 36 };
        modeConnection.Click += async (_, _) => await ConnectFromSettingsAsync();
        var content = new StackPanel { Spacing = 14, Children = { ConnectionRow(title, modeConnection) } };
        gameMode = OutputSelector();
        content.Children.Add(gameMode);
        modeHint = Text("在启动游戏前选择。切换模式前请先断开 PC 连接。", 12, false, AppPalette.Muted);
        content.Children.Add(modeHint);
        enhancementPanel = new StackPanel { Spacing = 14 };
        backendManagementHint = Text("", 12, false, AppPalette.Muted); enhancementPanel.Children.Add(backendManagementHint);
        enhancementMessage = Text("", 14, true);
        enhancementProgress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4 };
        enhancementPanel.Children.Add(enhancementMessage); enhancementPanel.Children.Add(enhancementProgress);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        actions.SizeChanged += (_, args) => actions.Orientation = args.NewSize.Width < 355 ? Orientation.Vertical : Orientation.Horizontal;
        enhancementAction = new Button { Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        enhancementCancel = new Button { Content = "取消" };
        useXbox = new Button { Content = "改用 Xbox 360" };
        enhancementAction.Click += async (_, _) => await RunEnhancementActionAsync();
        enhancementCancel.Click += (_, _) => enhancement.Cancel();
        useXbox.Click += async (_, _) => await SelectGameModeAsync(GameOutputMode.Xbox);
        actions.Children.Add(enhancementAction); actions.Children.Add(enhancementCancel); actions.Children.Add(useXbox);
        enhancementPanel.Children.Add(actions);
        installHint = Text("按需下载并校验官方组件。安装驱动需确认 Windows 管理员弹窗，可能短暂重连 USB 设备；请先完成文件传输。安装后需重启电脑，应用不会自动重启。", 12, false, AppPalette.Muted);
        enhancementPanel.Children.Add(installHint);
        enhancementGuide = Text("", 12, false, AppPalette.Muted);
        enhancementPanel.Children.Add(enhancementGuide);
        enhancementDetail = Text("", 12, false, AppPalette.Muted);
        enhancementIssue = new Expander { Header = "查看问题详情", Content = enhancementDetail,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
        enhancementPanel.Children.Add(enhancementIssue);
        var advanced = new StackPanel { Spacing = 12 };
        psUsage = EnhancedUsageNotice(compact: false);
        advanced.Children.Add(psUsage);
        advanced.Children.Add(Text($"自动管理使用 VIIPER {EnhancementComponents.BackendVersion} 和 USBIP {EnhancementComponents.DriverVersion}。Nintendo 体感增强版随应用提供，不会自动降级共享驱动。", 12, false, AppPalette.Muted));
        automaticBackend = new ToggleSwitch { Header = "自动管理 VIIPER（推荐）", IsOn = settings.ManageHapticBackend,
            OnContent = "由本应用启动和管理", OffContent = "手动连接其他软件的后端" };
        backendPort = new NumberBox { Header = "已有后端的本机端口", Minimum = 1024, Maximum = 65535,
            Value = settings.ViiperPort, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        automaticBackend.Toggled += async (_, _) => {
            if (!updatingBackendOptions) await ChangeBackendSettingsAsync(automaticBackend.IsOn, settings.ViiperPort, checkAfterChange: true);
        };
        backendPort.ValueChanged += async (_, args) => {
            if (updatingBackendOptions || !double.IsFinite(args.NewValue)) return;
            await ChangeBackendSettingsAsync(settings.ManageHapticBackend, (int)Math.Clamp(args.NewValue, 1024, 65535), checkAfterChange: false);
        };
        advanced.Children.Add(automaticBackend); advanced.Children.Add(backendPort);
        recheckEnhancement = new Button { Content = "重新检测（不安装）" };
        recheckEnhancement.Click += async (_, _) => await PrepareEnhancementAsync(recheck: true);
        advanced.Children.Add(recheckEnhancement);
        backendRequirements = Text("", 12, false, AppPalette.Muted);
        advanced.Children.Add(backendRequirements);
        advanced.Children.Add(Text("自动管理会复用已校验的组件，只有确认缺少时才提供安装入口；检测和切换管理方式不会下载或安装驱动。", 12, false, AppPalette.Muted));
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        links.Children.Add(new HyperlinkButton { Content = "VIIPER · GPL-3.0", NavigateUri = new(EnhancementComponents.BackendSource) });
        links.Children.Add(new HyperlinkButton { Content = "USBIP · 来源与许可", NavigateUri = new(EnhancementComponents.DriverSource) });
        advanced.Children.Add(links);
        enhancementPanel.Children.Add(new Expander { Header = "高级选项与组件来源", Content = advanced,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        content.Children.Add(enhancementPanel);
        lastEnhancementStatus = null; UpdateEnhancementUi();
        bool checkedOnLoad = false;
        content.Loaded += async (_, _) => {
            // Keep an attachment failure visible. A ping cannot clear a failed HID/audio check.
            if (checkedOnLoad || !UsesViiper || AppSettings.IsPreview || controller.Info.IsActive ||
                enhancement.Status.Phase != EnhancementPhase.Unchecked || controller.Info.Remedy == ConnectionRemedy.Enhancement) return;
            checkedOnLoad = true; await PrepareEnhancementAsync();
        };
        return Card(content, 24);
    }

    private async Task SelectGameModeAsync(GameOutputMode mode)
    {
        if (exiting || controller.Info.IsActive || ComponentsBusy) {
            SyncOutputSelector(controller.Presentation.Mode, false);
            return;
        }
        if (mode == settings.RequestedOutput) return;
        changingBackendSettings = true;
        settings.RequestedOutput = mode;
        ClearEnvironmentResult();
        SaveSettings();
        try {
            UpdateEnhancementUi();
            var previous = controller.Info;
            if (previous.Remedy is ConnectionRemedy.Driver or ConnectionRemedy.Restart or ConnectionRemedy.Enhancement)
                await controller.ClearErrorAsync(previous);
            // A successful PS audio check cannot certify a Nintendo HID, or vice versa.
            await enhancement.ResetSelectionAsync(keepBackend: UsesViiper);
        } finally {
            changingBackendSettings = false;
            lastEnhancementStatus = null;
            UpdateEnhancementUi();
            UpdateMappingSummary();
            UpdateMotionUi();
            UpdateOverviewModeHint();
            UpdateStatus(controller.Info);
        }
        if (UsesViiper) await PrepareEnhancementAsync();
    }

    private async Task RunEnhancementActionAsync()
    {
        if (exiting || controller.Info.IsActive || ComponentsBusy) return;
        if (controller.Presentation.NeedsRecheck) {
            await PrepareEnhancementAsync(recheck: true);
            return;
        }
        switch (enhancement.Status.NextAction(settings.ManageHapticBackend)) {
            case EnhancementAction.UseManaged:
                await ChangeBackendSettingsAsync(true, settings.ViiperPort, checkAfterChange: true);
                break;
            case EnhancementAction.Connect:
                await ConnectFromSettingsAsync();
                break;
            case EnhancementAction.Install:
                await PrepareEnhancementAsync(install: true);
                break;
            default:
                await PrepareEnhancementAsync(recheck: true);
                break;
        }
    }

    private void SyncBackendOptions()
    {
        updatingBackendOptions = true;
        try {
            if (automaticBackend is not null) automaticBackend.IsOn = settings.ManageHapticBackend;
            if (backendPort is not null) backendPort.Value = settings.ViiperPort;
        } finally { updatingBackendOptions = false; }
    }

    private async Task ChangeBackendSettingsAsync(bool managed, int port, bool checkAfterChange)
    {
        if (exiting || controller.Info.IsActive || ComponentsBusy) { SyncBackendOptions(); return; }
        if (settings.ManageHapticBackend == managed && settings.ViiperPort == port) return;
        changingBackendSettings = true;
        ClearEnvironmentResult();
        settings.ManageHapticBackend = managed; settings.ViiperPort = port;
        SaveSettings(); SyncBackendOptions();
        lastEnhancementStatus = null; UpdateEnhancementUi(); UpdateOverviewModeHint();
        try { await enhancement.StopOwnedAsync(); }
        finally { changingBackendSettings = false; lastEnhancementStatus = null; UpdateEnhancementUi(); UpdateStatus(controller.Info); }
        // Changing backend settings does not request installation or a virtual-device probe.
        if (UsesViiper && checkAfterChange) await PrepareEnhancementAsync();
    }

    private async Task<bool> PrepareEnhancementAsync(bool install = false, bool recheck = false)
    {
        if (exiting || controller.Info.IsActive || ComponentsBusy) return false;
        preparingEnhancement = true;
        lastEnhancementStatus = null; UpdateEnhancementUi();
        try {
            if (!UsesViiper) return false;
            bool ready = await enhancement.PrepareAsync(settings, install, verifyAgain: recheck);
            if (ready && controller.Info is { Remedy: ConnectionRemedy.Driver or ConnectionRemedy.Restart or ConnectionRemedy.Enhancement } error)
                await controller.ClearErrorAsync(error);
            return ready && !exiting;
        } catch (OperationCanceledException) { return false; }
        finally {
            preparingEnhancement = false;
            lastEnhancementStatus = null;
            UpdateEnhancementUi();
            // The user can navigate away while the prerequisites are checked.
            UpdateStatus(controller.Info);
        }
    }

    private void OpenOutputSettings()
    {
        NativeMethods.ShowExisting(WinRT.Interop.WindowNative.GetWindowHandle(this)); Activate();
        SelectPage("settings");
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
            if (selectedPage == "settings") (modeConnection?.Parent as FrameworkElement)?.StartBringIntoView();
        });
    }

    private void UpdateOverviewModeHint()
    {
        if (!cachedPages.TryGetValue("overview", out var overview)) return;
        var view = controller.Presentation;
        bool ps = view.PlayStation;
        bool failed = view.Info.Phase == ConnectionPhase.Error || view.NeedsBackendHelp;
        overview.Live.outputStatus.Text = view.Connected ? "游戏反馈" : view.OutputSummary;
        overview.Live.gameModeHelp.Text = view.Fallback ? ConnectionPresentation.FallbackMessage :
            failed && view.Info.Remedy == ConnectionRemedy.Bluetooth ? "先恢复蓝牙连接，当前手柄类型会保留。" :
            failed && view.Info.Remedy == ConnectionRemedy.Diagnostics ? "请查看连接诊断，当前手柄类型会保留。" :
            view.NeedsBackendHelp ? view.BackendSummary :
            view.UsesBackend ? view.AudioWarning ?? BackendFeedbackHint(view) :
            RumbleOff ? "支持 XInput，游戏震动已关闭。" : "支持 XInput 和普通游戏震动。";
        if (overview.Live.enhancedUsageNotice is { } notice) notice.Visibility = ps && !failed ? Visibility.Visible : Visibility.Collapsed;
        bool showMotion = !failed && settings.MotionEnabled(view.Mode);
        bool showAudio = view.Connected && view.Info.Output == GameOutputMode.DualSenseExperimental;
        overview.Live.motionEntry!.Visibility = showMotion ? Visibility.Visible : Visibility.Collapsed;
        overview.Live.audioRefreshEntry!.Visibility = showAudio ? Visibility.Visible : Visibility.Collapsed;
        overview.Live.enhancedActions!.Visibility = showMotion || showAudio ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool RumbleOff => !settings.RumbleEnabled || settings.RumbleStrength == 0;

    private string BackendFeedbackHint(ConnectionPresentation view)
    {
        bool motionEnabled = settings.MotionEnabled(view.Mode);
        string effect = view.Nintendo ? "HD 震动" : "PS 原生触觉";
        if (!view.Connected && motionEnabled && !RumbleOff)
            return view.Nintendo ? "六轴体感和 HD 震动需游戏或模拟器支持二代 Pro。" : "游戏支持 DualSense 原生触觉时，自动转换为 HD 震动。六轴体感需游戏支持。";
        string motion = !motionEnabled ? "体感已关闭" : !view.Connected ? "体感已开启" :
            controller.Motion?.Receiving == true ? "正在接收六轴输入" : "等待六轴输入，可打开体感测试查看原因";
        string rumble = RumbleOff ? "震动已关闭" :
            view.Connected && controller.ReceivingNativeHaptics ? (view.Nintendo ? "正在接收 HD 震动" : "正在将 PS 触觉转为 HD 震动") : effect + "需游戏支持";
        return motion + " · " + rumble;
    }

    private void UpdateEnhancementUi()
    {
        if (gameMode is null || enhancementPanel is null) return;
        var view = controller.Presentation;
        var state = view.Enhancement;
        bool active = view.Info.IsActive, native = controller.ReceivingNativeHaptics;
        bool busy = ComponentsBusy;
        var key = (view.Info.Phase, view.Info.Remedy, view.Info.Output, view.Requested, view.AudioWarning, native, busy, RumbleOff);
        if (ReferenceEquals(lastEnhancementStatus, state) && lastEnhancementView == key) return;
        lastEnhancementStatus = state; lastEnhancementView = key;
        SyncOutputSelector(view.Mode, !active && !busy);
        modeConnection!.Content = view.Info.ActionText;
        modeConnection.Style = (Style)Application.Current.Resources[active ? "DefaultButtonStyle" : "AccentButtonStyle"];
        bool showConnect = active || !UsesViiper || state.Ready && !view.NeedsRecheck;
        modeConnection.Visibility = showConnect ? Visibility.Visible : Visibility.Collapsed;
        modeConnection.IsEnabled = view.Info.CanStop || view.Info.CanStart && !busy;
        bool nintendo = view.Requested == GameOutputMode.Switch2Pro;
        modeHint!.Text = view.Fallback ? ConnectionPresentation.FallbackMessage :
            view.OutputHint + (active ? "\n结束当前连接后可切换手柄类型。" : "");
        modeHint.Foreground = Brush(view.Fallback ? "925617" : AppPalette.Muted);
        psUsage!.Visibility = nintendo ? Visibility.Collapsed : Visibility.Visible;
        backendRequirements!.Text = (nintendo ? "自动管理支持 0x05 和 0x09 六轴报告。若使用外部后端，需支持 ns2pro、WinUSB 与 0x09 体感，否则 Steam 可能只识别按键。" :
            "外部后端需支持 DualSense VPCM V5。") + "连接器只访问本机端口。";
        enhancementPanel.Visibility = view.UsesBackend ? Visibility.Visible : Visibility.Collapsed;
        backendManagementHint!.Visibility = settings.ManageHapticBackend ? Visibility.Collapsed : Visibility.Visible;
        backendManagementHint.Text = "外部后端由其他软件管理。请先在原软件中启动 VIIPER。";
        enhancementMessage!.Text = changingBackendSettings ? "正在切换后端设置…" :
            view.Connected && RumbleOff && view.AudioWarning is null ? view.OutputLabel + " 已连接，游戏震动已关闭。" :
            view.EnhancementMessage(native);
        enhancementProgress!.Visibility = busy && !active ? Visibility.Visible : Visibility.Collapsed;
        enhancementProgress.IsIndeterminate = state.Phase != EnhancementPhase.Downloading;
        enhancementProgress.Value = state.Progress * 100;
        enhancementAction!.Content = changingBackendSettings ? "正在切换…" :
            view.NeedsRecheck ? "重新检测" : state.ActionText(settings.ManageHapticBackend);
        enhancementAction.Visibility = showConnect ? Visibility.Collapsed : Visibility.Visible;
        enhancementAction.IsEnabled = !busy && !active && !AppSettings.IsPreview;
        enhancementCancel!.Visibility = busy && !active ? Visibility.Visible : Visibility.Collapsed;
        enhancementCancel.IsEnabled = state.Busy && state.Phase != EnhancementPhase.InstallingDriver;
        useXbox!.Visibility = !busy && !active && state.Phase is EnhancementPhase.Error or EnhancementPhase.Conflict
            or EnhancementPhase.RestartRequired or EnhancementPhase.NotInstalled ? Visibility.Visible : Visibility.Collapsed;
        bool needsInstall = settings.ManageHapticBackend && state.NextAction(true) == EnhancementAction.Install && !busy && !active;
        installHint!.Visibility = needsInstall ? Visibility.Visible : Visibility.Collapsed;
        installHint.Text = state.Missing.HasFlag(MissingEnhancementComponents.Driver) ?
            "仅安装缺少的组件，已校验的下载会复用。驱动安装需确认管理员弹窗，可能短暂重连 USB 设备；完成后需重启电脑，应用不会自动重启。" :
            "仅下载并部署 VIIPER 后端，复用已安装驱动，无需重新安装驱动，也无需重启电脑。";
        enhancementGuide!.Visibility = active || view.NeedsRecheck || state.Phase == EnhancementPhase.Unchecked ?
            Visibility.Collapsed : Visibility.Visible;
        enhancementGuide.Text = changingBackendSettings ? "正在切换设置，请稍候。" :
            state.Phase == EnhancementPhase.Downloading ? "正在下载并校验缺少的组件，已安装的组件会保留。" :
            state.Phase == EnhancementPhase.InstallingDriver ? "请按 Windows 提示完成驱动安装；应用不会自动重启电脑。" :
            state.Busy ? "正在检测输出组件，请稍候。" :
            state.Ready && nintendo ? "连接后再打开游戏。此模式不创建音频设备，也不会自动切回 Xbox。" :
            state.Ready ? "连接后再启动游戏。部分游戏需关闭该游戏的 Steam Input。" :
            !settings.ManageHapticBackend ? "可由原软件启动后点「重新检测」，或改用本应用自动管理并检测。切换管理方式不会安装组件。" :
            state.Phase == EnhancementPhase.RestartRequired ? "安装已完成，无需重复安装。保存工作并重启电脑，然后点「重新检测」。" :
            state.Phase is EnhancementPhase.Error or EnhancementPhase.Conflict ?
                (string.IsNullOrWhiteSpace(state.Detail) ? "处理后请重新检测。" : "可展开「查看问题详情」，处理后重新检测。") :
            needsInstall ? nintendo ? "安装后将验证 Switch 2 Pro 虚拟手柄。" : "安装后将验证 DualSense 和触觉音频。" :
            "检测会复用已有组件，不会下载或重新安装。";
        enhancementDetail!.Text = state.Detail;
        enhancementIssue!.Visibility = !string.IsNullOrWhiteSpace(state.Detail) && !busy ? Visibility.Visible : Visibility.Collapsed;
        automaticBackend!.IsEnabled = !busy && !active;
        backendPort!.IsEnabled = !busy && !active;
        recheckEnhancement!.IsEnabled = !busy && !active && !AppSettings.IsPreview;
        backendPort.Visibility = settings.ManageHapticBackend ? Visibility.Collapsed : Visibility.Visible;
    }
}
