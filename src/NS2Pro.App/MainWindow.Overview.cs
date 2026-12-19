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

public sealed partial class MainWindow
{
    private readonly TextBlock badge = Text("", 12, true);
    private readonly Border statusPill = new() { CornerRadius = new(15), Padding = new(12, 5, 12, 5),
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };

    private static Grid ConnectionRow(FrameworkElement left, FrameworkElement right)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(right, 1); row.Children.Add(left); row.Children.Add(right);
        return row;
    }

    private ComboBox GripSelector()
    {
        var selector = new ComboBox {
            Name = "PhysicalController", MinWidth = 210, MaxWidth = 252, HorizontalAlignment = HorizontalAlignment.Left,
            FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Items = { ControllerGrip.Pro.Name(), ControllerGrip.JoyPair.Name() }, SelectedIndex = (int)settings.Grip
        };
        AutomationProperties.SetName(selector, "要连接的实体手柄");
        ToolTipService.SetToolTip(selector, "选择要连接的实体手柄。游戏看到的手柄可单独设置。");
        live.gripSelector = selector;
        selector.SelectionChanged += async (_, _) => {
            if (selector.SelectedIndex < 0 || selector.SelectedIndex == (int)settings.Grip) return;
            var previous = controller.Info;
            if (!previous.CanStart || ComponentsBusy || exiting) { selector.SelectedIndex = (int)settings.Grip; return; }
            settings.Grip = (ControllerGrip)selector.SelectedIndex;
            SaveSettings();
            if (previous.Phase == ConnectionPhase.Error) await controller.ClearErrorAsync(previous);
            UpdateMappingSummary();
            UpdateStatus(controller.Info);
            UpdateLiveInput();
        };
        return selector;
    }

    private void BuildOverview()
    {
        title.Text = "连接总览"; subtitle.Text = "";
        var current = live;
        var actions = new StackPanel { Spacing = 11, VerticalAlignment = VerticalAlignment.Center };
        live.modelTitle = Text(settings.Grip.Name(), 19, true);
        actions.Children.Add(new Grid { Children = { GripSelector(), live.modelTitle } });
        actions.Children.Add(statusText);
        actions.Children.Add(live.connectionHint);
        var test = new Button { Content = "手柄测试", Height = 40, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        test.Click += (_, _) => OpenTest();
        live.openTest = test;
        var xboxRecovery = new Button { Height = 40 };
        xboxRecovery.Click += async (_, _) => {
            try { await OpenXboxRecoveryAsync(); } catch (Exception error) { await ShowInfoAsync("驱动检查未完成", error.Message); }
        };
        live.xboxRecovery = xboxRecovery;
        var retry = new Button { Content = "重试连接", Height = 40 };
        retry.Click += async (_, _) => {
            try { await BeginConnectionAsync(); } catch (Exception error) { await ShowInfoAsync("连接未完成", error.Message); }
        };
        live.retry = retry;
        var sync = SyncHint.LocationButton();
        live.sync = sync;
        actions.Children.Add(new StackPanel { Spacing = 10, Orientation = Orientation.Horizontal,
            Children = { test, connectButton, sync, xboxRecovery, retry } });
        var dismiss = new HyperlinkButton { Content = "知道了", Padding = new(2, 0, 2, 0), FontSize = 11 };
        live.dismissTip = dismiss;
        dismiss.Click += (_, _) => {
            settings.DismissConnectionNotice(); SaveSettings();
            current.tipDismissed = true; UpdateStatus(controller.Info);
        };
        var device = ConnectionRow(addressText, dismiss);
        device.HorizontalAlignment = HorizontalAlignment.Left;
        live.deviceLine = device; actions.Children.Add(device);
        controllerView.Height = 238;
        var hero = new Grid { ColumnSpacing = 12 };
        hero.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        var illustration = new ColumnDefinition { Width = new(260) };
        hero.ColumnDefinitions.Add(illustration);
        hero.Children.Add(actions); Grid.SetColumn(controllerView, 1); hero.Children.Add(controllerView);
        hero.SizeChanged += (_, e) => {
            double width = e.NewSize.Width;
            var model = current.controllerView;
            model.Visibility = width < 402 ? Visibility.Collapsed : Visibility.Visible;
            double size = width < 402 ? 0 : Math.Min(Math.Clamp(width * .34, 125, 315), width - 270);
            illustration.Width = new(size);
            model.Height = Math.Clamp(size, 152, 255);
        };
        page.Children.Add(Card(hero, 20));

        var battery = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 13 };
        live.batteryIcon.VerticalAlignment = VerticalAlignment.Center;
        battery.Children.Add(live.batteryIcon); battery.Children.Add(new StackPanel { Spacing = 2, Children = { batteryText, live.batteryState } });
        live.rateTitle = Text("", 12, false, AppPalette.Muted);
        live.proPower = battery;
        live.pairPower = Text("", 19, true);
        var power = new Grid { Children = { battery, live.pairPower } };
        ToolTipService.SetToolTip(live.forwardingText, "最近 2 秒的中位转发耗时：应用收到输入，到 Xbox 驱动提交或 VIIPER 本机网络写入完成，含软件排队。不含无线传输、游戏处理和屏幕显示延迟。");
        live.metrics = new Grid { ColumnSpacing = 10 };
        foreach (var metric in new[] { Metric(live.rateTitle, hzText), Metric(Text("本机转发耗时", 12, false, AppPalette.Muted), live.forwardingText),
            Metric(Text("手柄电量", 12, false, AppPalette.Muted), power) }) {
            Grid.SetColumn(metric, live.metrics.ColumnDefinitions.Count);
            live.metrics.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            live.metrics.Children.Add(metric);
        }
        live.metrics.SizeChanged += (_, e) => {
            double size = e.NewSize.Width < 530 ? 17 : 23;
            current.hzText.FontSize = current.forwardingText.FontSize = current.batteryText.FontSize = size;
            battery.Spacing = size < 20 ? 4 : 10;
            current.pairPower!.FontSize = size < 20 ? 15 : 19;
        };
        page.Children.Add(live.metrics);
        var modeSettings = new HyperlinkButton { Content = "选择游戏输出", Padding = new(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        modeSettings.Click += (_, _) => OpenOutputSettings();
        var mode = new StackPanel { Spacing = 5, Children = { live.outputStatus, live.gameModeHelp } };
        live.motionEntry = new HyperlinkButton { Content = "体感测试与校准", Padding = new(0) };
        live.motionEntry.Click += (_, _) => OpenMotionTest();
        live.audioRefreshEntry = new HyperlinkButton { Content = "重新切换声音输出", Padding = new(0) };
        live.audioRefreshEntry.Click += async (_, _) => await RefreshAudioOutputAsync();
        var shortcuts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Visibility = Visibility.Collapsed,
            Children = { live.motionEntry, live.audioRefreshEntry } };
        shortcuts.SizeChanged += (_, args) => {
            bool narrow = args.NewSize.Width < 340;
            shortcuts.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
            shortcuts.Spacing = narrow ? 4 : 16;
        };
        live.enhancedActions = shortcuts;
        live.enhancedUsageNotice = EnhancedUsageNotice(compact: true);
        highRateView = new(this, ControllerService.HighRateSupported);
        page.Children.Add(Card(new StackPanel { Spacing = 10, Children = {
            ConnectionRow(mode, modeSettings), shortcuts, live.enhancedUsageNotice,
            new Border { Height = 1, Background = Brush("EEEEEE") }, MappingPreview(),
            new Border { Height = 1, Background = Brush("EEEEEE") }, highRateView.View
        } }, 16));
        var replace = new HyperlinkButton { Content = "更换手柄", Padding = new(4, 0, 4, 0) };
        replace.Click += async (_, _) => await ReplaceControllerAsync();
        ToolTipService.SetToolTip(replace, "断开当前连接并查找新手柄。收到新手柄的有效输入后才会替换记忆。");
        var help = new HyperlinkButton { Content = "连接帮助", Padding = new(4, 0, 4, 0) };
        help.Click += (_, _) => SelectPage("setup");
        page.Children.Add(ConnectionRow(Text("保留原有 NS2 配对，无需在 Windows 中手动配对。", 12, false, AppPalette.Muted),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { replace, help } }));
    }

    private bool refreshingAudio;
    private async Task RefreshAudioOutputAsync()
    {
        if (exiting || refreshingAudio) return;
        refreshingAudio = true;
        try {
            bool restored = false;
            try {
                // The tray can disconnect and reconnect while the confirmation is open.
                if (controller.GetAudioRefresh() is { } refresh) {
                    var confirmation = await ShowDialogAsync(new ContentDialog {
                        Title = "重新切换声音输出？",
                        Content = "确认后，Windows 默认播放设备会短暂切到本次连接的虚拟手柄，再切回当前的扬声器或耳机。电脑声音会短暂中断，音量和麦克风设置不会改变。",
                        PrimaryButtonText = "确认切换", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close
                    });
                    if (exiting || confirmation != ContentDialogResult.Primary) return;
                    restored = await refresh();
                }
            } catch (Exception error) {
                if (!exiting) AppLog.Write("warn", "重新切换声音输出未完成：" + error.Message);
            }
            if (exiting) return;
            if (restored) {
                await ShowInfoAsync("已切回原来的默认播放设备", "请播放一段声音，确认能否听到。");
                return;
            }
            var result = await ShowDialogAsync(new ContentDialog {
                Title = "未能完成声音切换",
                Content = "手柄连接或可用的播放设备可能已变化。请在 Windows 设置的「系统 → 声音」中选择扬声器或耳机。",
                PrimaryButtonText = "打开声音设置", CloseButtonText = "关闭", DefaultButton = ContentDialogButton.Close
            });
            if (exiting || result != ContentDialogResult.Primary) return;
            try { if (await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:sound"))) return; }
            catch (Exception error) { if (!exiting) AppLog.Write("warn", "无法打开声音设置：" + error.Message); }
            if (!exiting) await ShowInfoAsync("无法打开声音设置", "请按 Win + I 打开「系统 → 声音」，选择扬声器或耳机。");
        } finally { refreshingAudio = false; }
    }

    private void UpdateOverview(ConnectionPresentation state)
    {
        var info = state.Info;
        bool pair = settings.Grip == ControllerGrip.JoyPair;
        live.gripSelector!.Visibility = info.IsActive ? Visibility.Collapsed : Visibility.Visible;
        live.modelTitle!.Visibility = info.IsActive ? Visibility.Visible : Visibility.Collapsed;
        live.pairPower!.Visibility = pair ? Visibility.Visible : Visibility.Collapsed;
        live.proPower!.Visibility = pair ? Visibility.Collapsed : Visibility.Visible;
        if (pair) ToolTipService.SetToolTip(live.pairPower, controller.BatteryIsSnapshot ?
            "左手柄实时电量。右手柄切到公共体感报告后，保留上次读取的电量。" : "左右手柄各自的剩余电量");
        bool idle = info.Phase == ConnectionPhase.Idle;
        bool driver = info.Remedy == ConnectionRemedy.Driver;
        bool connected = state.Connected;
        statusText.Text = connected ? state.OutputSummary :
            idle && state.RequiresSetup ? "连接前请先检查 Nintendo 输出组件。" :
            idle && pair ? "从主机取下两只手柄，点击「连接手柄」。" :
            idle ? "先拔掉 USB 线，点击「连接手柄」。" :
            state.FallbackBlocked ? "DualSense 暂时不可用。" : info.Message;
        live.connectionHint.Text = info.Phase switch {
            ConnectionPhase.Connected when pair => "左右已合并，游戏中显示为一只手柄。" + (state.UsesBackend && settings.MotionEnabled(state.Mode) ? "体感来自右手柄。" : ""),
            ConnectionPhase.Connected => "回到 NS2 前先断开 PC，再按 HOME。",
            ConnectionPhase.Idle when state.RequiresSetup => "完成检测后再长按手柄上的 SYNC 键。",
            ConnectionPhase.Idle => settings.Grip.SyncInstructions(),
            ConnectionPhase.Error when state.FallbackBlocked => driver ?
                "可先检查 DualSense。仅备用 Xbox 360 需要安装驱动。" :
                "可先检查 DualSense。备用 Xbox 驱动需重启后生效。",
            ConnectionPhase.Error when driver => "需管理员确认，安装后可能需要重启。",
            ConnectionPhase.Error when info.Remedy == ConnectionRemedy.Bluetooth => "开启蓝牙后，可在连接指南中重新检查。",
            ConnectionPhase.WaitingForInput => "游戏输入已暂停，请操作按键或摇杆。",
            ConnectionPhase.Searching when state.UsesBackend => "输出组件已就绪，正在等待手柄。",
            _ => ""
        };
        live.connectionHint.Visibility = live.connectionHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        live.openTest!.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        live.xboxRecovery!.Visibility = state.FallbackBlocked ? Visibility.Visible : Visibility.Collapsed;
        live.xboxRecovery.Content = driver ? "安装 Xbox 驱动" : "重新检查 Xbox";
        live.xboxRecovery.IsEnabled = !ComponentsBusy;
        live.retry!.Visibility = info.Remedy is ConnectionRemedy.Bluetooth or ConnectionRemedy.Diagnostics or ConnectionRemedy.Enhancement ?
            Visibility.Visible : Visibility.Collapsed;
        SyncHint.SetDevice(live.sync!, pair);
        live.sync!.Visibility = idle && !state.RequiresSetup || info.Phase == ConnectionPhase.Searching ? Visibility.Visible : Visibility.Collapsed;
        connectButton.Style = (Style)Application.Current.Resources[connected ? "DefaultButtonStyle" : "AccentButtonStyle"];
        live.metrics!.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        string rateTitle = pair ? "合计回报率" : "回报率";
        if (live.rateTitle!.Text != rateTitle) {
            live.rateTitle.Text = rateTitle;
            ToolTipService.SetToolTip(hzText, pair ? "最近 2 秒左右手柄合并后的报告频率，不代表单只手柄的回报率。" :
                "最近 2 秒实际收到的蓝牙输入报告频率。与震动频率不同，也不是游戏帧率。");
        }
        hzText.Text = connected ? $"{info.Hertz:F0} Hz" : "—";
        live.forwardingText.Text = connected && controller.Performance.ForwardMedianMilliseconds is { } latency ? $"{latency:F1} ms" : "—";
        string suffix = pair ? " · 双手柄" : info.Address is { Length: >= 5 } address ? " · ••:••:" + address[^5..] : "";
        bool showTip = connected && settings.ShouldShowConnectionNotice && !live.tipDismissed;
        live.dismissTip!.Visibility = showTip ? Visibility.Visible : Visibility.Collapsed;
        addressText.Text = connected ? "蓝牙 LE" + suffix + (showTip ? " · 灯闪属正常现象" : "") :
            idle ? info.Message : "";
        live.deviceLine!.Visibility = addressText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        highRateView?.Refresh(info, controller.HighRateStatus);
        UpdateOverviewModeHint();
    }

    private void UpdateBattery(ControllerInput? state)
    {
        if (settings.Grip == ControllerGrip.JoyPair) {
            var (left, right) = controller.JoyBatteries;
            static string Percent(int? value) => value is null ? "—" : $"{value}%";
            live.pairPower!.Text = state is null ? "—" : $"左 {Percent(left)}   右 {Percent(right)}" +
                (controller.BatteryIsSnapshot && right.HasValue ? " ⁎" : "");
            return;
        }
        int? battery = controller.HasBatteryReading ? state?.BatteryPercent : null;
        bool snapshot = controller.BatteryIsSnapshot;
        batteryText.Text = battery is null ? "—" : $"{battery}%";
        live.batteryIcon.Update(battery, state?.IsCharging ?? false, state?.HasExternalPower ?? false, snapshot);
        live.batteryState.Text = snapshot ? "上次读取" : state?.IsCharging == true ? "正在充电" : "已接电源，未充电";
        live.batteryState.Visibility = battery is not null && (snapshot || state is { IsCharging: true } or { HasExternalPower: true }) ? Visibility.Visible : Visibility.Collapsed;
    }
}
