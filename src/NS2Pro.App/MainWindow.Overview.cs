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

    private void BuildOverview()
    {
        title.Text = "连接总览"; subtitle.Text = "";
        var current = live;
        var actions = new StackPanel { Spacing = 11, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(Text("Switch 2 Pro Controller", 19, true));
        actions.Children.Add(statusText);
        actions.Children.Add(live.connectionHint);
        var test = new Button { Content = "手柄测试", Height = 40, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        test.Click += (_, _) => SelectPage("test");
        live.openTest = test;
        var modeRepair = new Button { Content = "检查增强模式", Height = 40 };
        modeRepair.Click += (_, _) => OpenEnhancementSettings();
        live.modeRepair = modeRepair;
        var retry = new Button { Content = "重试连接", Height = 40 };
        retry.Click += async (_, _) => {
            try { await BeginConnectionAsync(); } catch (Exception error) { await ShowInfoAsync("连接未完成", error.Message); }
        };
        live.retry = retry;
        var sync = SyncHint.LocationButton();
        live.sync = sync;
        actions.Children.Add(new StackPanel { Spacing = 10, Orientation = Orientation.Horizontal,
            Children = { test, connectButton, sync, modeRepair, retry } });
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
        ToolTipService.SetToolTip(hzText, "最近 2 秒实际收到的蓝牙输入报告频率。与震动频率不同，也不是游戏帧率。");
        ToolTipService.SetToolTip(live.forwardingText, "最近 2 秒的中位转发耗时：应用收到输入，到 Xbox 驱动提交或 DualSense 本机网络写入完成，含软件排队。不含无线传输、游戏处理和屏幕显示延迟。");
        live.metrics = new Grid { ColumnSpacing = 10 };
        foreach (var metric in new[] { Metric("回报率", hzText), Metric("本机转发耗时", live.forwardingText), Metric("手柄电量", battery) }) {
            Grid.SetColumn(metric, live.metrics.ColumnDefinitions.Count);
            live.metrics.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            live.metrics.Children.Add(metric);
        }
        live.metrics.SizeChanged += (_, e) => {
            double size = e.NewSize.Width < 530 ? 17 : 23;
            current.hzText.FontSize = current.forwardingText.FontSize = current.batteryText.FontSize = size;
            battery.Spacing = size < 20 ? 4 : 10;
        };
        page.Children.Add(live.metrics);
        var modeSettings = new HyperlinkButton { Content = "游戏模式", Padding = new(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        modeSettings.Click += (_, _) => OpenEnhancementSettings();
        var mode = new StackPanel { Spacing = 5, Children = { live.outputStatus, live.gameModeHelp } };
        live.motionEntry = new HyperlinkButton { Content = "体感测试与校准", Padding = new(0) };
        live.motionEntry.Click += (_, _) => OpenMotionTest();
        live.enhancedUsageNotice = EnhancedUsageNotice(compact: true);
        page.Children.Add(Card(new StackPanel { Spacing = 10, Children = {
            ConnectionRow(mode, modeSettings), live.motionEntry, live.enhancedUsageNotice,
            new Border { Height = 1, Background = Brush("EEEEEE") }, MappingPreview()
        } }, 16));
        var replace = new HyperlinkButton { Content = "更换手柄", Padding = new(4, 0, 4, 0) };
        replace.Click += async (_, _) => await ReplaceControllerAsync();
        ToolTipService.SetToolTip(replace, "断开当前连接并查找新手柄。收到新手柄的有效输入后才会替换记忆。");
        var help = new HyperlinkButton { Content = "连接帮助", Padding = new(4, 0, 4, 0) };
        help.Click += (_, _) => SelectPage("setup");
        page.Children.Add(ConnectionRow(Text("保留原有 NS2 配对，无需在 Windows 中手动配对。", 12, false, AppPalette.Muted),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { replace, help } }));
    }

    private void UpdateOverview(ConnectionPresentation state)
    {
        var info = state.Info;
        bool idle = info.Phase == ConnectionPhase.Idle;
        bool driver = info.Remedy == ConnectionRemedy.Driver;
        bool connected = state.Connected;
        statusText.Text = connected ? "本次输出 · " + state.OutputLabel :
            idle ? "先拔掉 USB 线，点击「连接手柄」。" :
            driver && settings.PreferNativeHaptics ? "增强未就绪，通用驱动缺失。" : info.Message;
        live.connectionHint.Text = info.Phase switch {
            ConnectionPhase.Connected => "回到 NS2 前先断开 PC，再按 HOME。",
            ConnectionPhase.Idle => "再长按充电口旁的 SYNC 键，直到指示灯循环闪烁。",
            ConnectionPhase.Error when driver => "需管理员确认，安装后可能需要重启。",
            ConnectionPhase.Error when info.Remedy == ConnectionRemedy.Bluetooth => "开启蓝牙后，可在连接指南中重新检查。",
            ConnectionPhase.WaitingForInput => "游戏输入已暂停，请操作按键或摇杆。",
            ConnectionPhase.Searching when state.Enhanced => "增强组件已就绪，正在等待手柄。",
            _ => ""
        };
        live.connectionHint.Visibility = live.connectionHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        live.openTest!.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        live.modeRepair!.Visibility = driver && settings.PreferNativeHaptics ? Visibility.Visible : Visibility.Collapsed;
        live.retry!.Visibility = info.Remedy is ConnectionRemedy.Bluetooth or ConnectionRemedy.Diagnostics or ConnectionRemedy.Enhancement ?
            Visibility.Visible : Visibility.Collapsed;
        live.sync!.Visibility = idle || info.Phase == ConnectionPhase.Searching ? Visibility.Visible : Visibility.Collapsed;
        connectButton.Style = (Style)Application.Current.Resources[connected ? "DefaultButtonStyle" : "AccentButtonStyle"];
        live.metrics!.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        hzText.Text = connected ? $"{info.Hertz:F0} Hz" : "—";
        live.forwardingText.Text = connected && controller.Performance.ForwardMedianMilliseconds is { } latency ? $"{latency:F1} ms" : "—";
        string suffix = info.Address is { Length: >= 5 } address ? " · ••:••:" + address[^5..] : "";
        bool showTip = connected && settings.ShouldShowConnectionNotice && !live.tipDismissed;
        live.dismissTip!.Visibility = showTip ? Visibility.Visible : Visibility.Collapsed;
        addressText.Text = connected ? "蓝牙 LE" + suffix + (showTip ? " · 灯闪属正常现象" : "") :
            idle ? info.Message : "";
        live.deviceLine!.Visibility = addressText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateOverviewModeHint();
    }

    private void UpdateBattery(ControllerInput? state)
    {
        int? battery = controller.HasBatteryReading ? state?.BatteryPercent : null;
        bool snapshot = controller.BatteryIsSnapshot;
        batteryText.Text = battery is null ? "—" : $"{battery}%";
        live.batteryIcon.Update(battery, state?.IsCharging ?? false, state?.HasExternalPower ?? false, snapshot);
        live.batteryState.Text = snapshot ? "上次读取" : state?.IsCharging == true ? "正在充电" : "已接电源，未充电";
        live.batteryState.Visibility = battery is not null && (snapshot || state is { IsCharging: true } or { HasExternalPower: true }) ? Visibility.Visible : Visibility.Collapsed;
    }
}
