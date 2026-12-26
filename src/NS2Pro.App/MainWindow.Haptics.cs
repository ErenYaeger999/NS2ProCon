using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NS2Pro.Core;
using NS2Pro.App.Services;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private readonly List<Button> rumbleTests = new();
    private TextBlock? rumbleStatus, rumbleTelemetry;
    private Button? rumbleStop;
    private Grid? psDemo;

    private UIElement RumbleTestCard()
    {
        var content = new StackPanel { Spacing = 13 };
        var heading = new Grid();
        heading.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading.Children.Add(Text("震动测试", 17, true));
        rumbleStop = new Button { Content = "立即停止" };
        rumbleStop.Click += (_, _) => controller.StopRumble();
        Grid.SetColumn(rumbleStop, 1); heading.Children.Add(rumbleStop); content.Children.Add(heading);
        content.Children.Add(Text("轻握手柄，选择一种效果。测试会暂时接管震动，结束后自动恢复。", 12, false, AppPalette.Muted));
        var preview = new Button { Content = "体验 PS 转 HD", Name = "TestDualSenseHd" };
        preview.Click += (_, _) => { controller.TestRumble(HapticTest.DualSenseHd); UpdateRumbleStatus(); };
        rumbleTests.Add(preview);
        psDemo = ConnectionRow(new StackPanel { Spacing = 4, Children = {
            Text("PS 触觉转换", 15, true),
            Text("无需启动游戏。先左侧低频，再右侧高频，最后两侧从低到高，约 2 秒。", 12, false, AppPalette.Muted)
        } }, preview);
        psDemo.Visibility = CurrentOutputMode == GameOutputMode.DualSenseExperimental ? Visibility.Visible : Visibility.Collapsed;
        content.Children.Add(psDemo);
        var buttons = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 6, ItemWidth = 104, ItemHeight = 46 };
        foreach (var (label, pattern) in new[] { ("低频", HapticTest.Low), ("高频", HapticTest.High),
            ("左侧", HapticTest.Left), ("右侧", HapticTest.Right), ("轻点", HapticTest.Click), ("连续短脉冲", HapticTest.Pulses) }) {
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(0, 0, 8, 8) };
            button.Click += (_, _) => { controller.TestRumble(pattern); UpdateRumbleStatus(); };
            rumbleTests.Add(button); buttons.Children.Add(button);
        }
        content.Children.Add(buttons);
        rumbleStatus = Text("连接手柄后可测试震动", 12, false, AppPalette.Muted);
        rumbleTelemetry = Text("", 11, false, AppPalette.Muted);
        content.Children.Add(rumbleStatus); content.Children.Add(rumbleTelemetry);
        return Card(content, 22);
    }

    private UIElement RumbleSettingsCard()
    {
        var content = new StackPanel { Spacing = 14, Children = { Text("手柄震动", 17, true) } };
        var toggle = new ToggleSwitch { Header = "游戏震动", IsOn = settings.RumbleEnabled,
            OnContent = "跟随游戏反馈", OffContent = "已关闭" };
        var slider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 5,
            Header = $"震动强度 · {settings.RumbleStrength:P0}", Value = settings.RumbleStrength * 100,
            IsEnabled = settings.RumbleEnabled };
        toggle.Toggled += (_, _) => {
            settings.RumbleEnabled = toggle.IsOn; slider.IsEnabled = toggle.IsOn;
            controller.ConfigureRumble(); SaveSettings(); UpdateRumbleStatus();
        };
        slider.ValueChanged += (_, args) => {
            settings.RumbleStrength = args.NewValue / 100;
            slider.Header = $"震动强度 · {settings.RumbleStrength:P0}";
            controller.ConfigureRumble(); ScheduleSave(); UpdateRumbleStatus();
        };
        content.Children.Add(toggle); content.Children.Add(slider);
        content.Children.Add(Text("强度对所有手柄类型生效。可在「手柄测试」中分别试用左右震动。", 12, false, AppPalette.Muted));
        return Card(content, 24);
    }

    private void UpdateRumbleStatus()
    {
        var status = controller.Haptics;
        bool ps = CurrentOutputMode == GameOutputMode.DualSenseExperimental;
        if (psDemo is not null) psDemo.Visibility = ps ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in rumbleTests) button.IsEnabled = controller.Info.Phase == ConnectionPhase.Connected && status.Ready && status.Enabled && settings.RumbleStrength > 0;
        if (rumbleStop is not null) rumbleStop.IsEnabled = status.Ready;
        if (rumbleStatus is not null) rumbleStatus.Text = status.Faulted ? status.Message :
            !settings.RumbleEnabled || settings.RumbleStrength == 0 ? "震动已关闭，可在设置中开启或调整强度" :
            !status.Ready ? status.Message : status.Testing ? "正在测试 · 自动停止，也可随时点「立即停止」" :
            controller.Info.Phase != ConnectionPhase.Connected ? "等待手柄输入恢复" :
            CurrentOutputMode != GameOutputMode.Xbox ? controller.Presentation.EnhancementMessage(controller.ReceivingNativeHaptics) :
            "震动已就绪 · 可选择效果，或在游戏中体验";
        if (rumbleTelemetry is not null) {
            rumbleTelemetry.Text = ps ? $"游戏触觉转 HD {status.NintendoWritten:N0} 包 · 手柄震动写入 {status.Writes:N0} 次" :
                CurrentOutputMode == GameOutputMode.Switch2Pro ? $"手柄震动写入 {status.Writes:N0} 次" :
                $"游戏反馈 {status.Feedback:N0} 次 · 低频 {status.Low / 255d:P0} / 高频 {status.High / 255d:P0}";
            rumbleTelemetry.Visibility = status.Ready ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
