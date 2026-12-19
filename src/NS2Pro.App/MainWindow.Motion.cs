using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NS2Pro.App.Controls;
using NS2Pro.App.Services;
using NS2Pro.Core;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private Border? motionSettings;
    private ToggleSwitch? motionToggle;
    private TextBlock? motionSettingHint, motionMessage, motionMetrics, motionSupport;
    private bool syncingMotion;
    private Button? motionCalibrate;
    private ProgressBar? motionProgress;
    private MotionView? motionView;
    private HyperlinkButton? motionSettingsLink;
    private Border? motionFirstUse;
    private TextBlock? motionNextStep;

    private void OpenMotionTest() => OpenTest(TestSection.Motion);

    private UIElement MotionSettingsCard()
    {
        var content = new StackPanel { Spacing = 12, Children = { Text("体感输入", 17, true) } };
        motionToggle = new ToggleSwitch { Header = "六轴体感", IsOn = settings.MotionEnabled(settings.RequestedOutput),
            OnContent = "跟随手柄转动", OffContent = "关闭体感输入" };
        motionToggle.Toggled += (_, _) => {
            if (syncingMotion) return;
            if (controller.Info.IsActive || !UsesViiper) { UpdateMotionOptions(); return; }
            if (settings.RequestedOutput == GameOutputMode.Switch2Pro) settings.SwitchMotionEnabled = motionToggle.IsOn;
            else settings.DualSenseMotionEnabled = motionToggle.IsOn;
            SaveSettings(); UpdateMotionUi(); UpdateOverviewModeHint();
        };
        content.Children.Add(motionToggle);
        motionSupport = Text("", 12, false, AppPalette.Muted);
        content.Children.Add(motionSupport);
        motionSettingHint = Text("首次使用建议到「手柄测试」静置校准。", 12, false, AppPalette.Muted);
        content.Children.Add(motionSettingHint);
        var test = new HyperlinkButton { Content = "打开体感测试", Padding = new(0) };
        test.Click += (_, _) => OpenMotionTest();
        content.Children.Add(test);
        motionSettings = Card(content, 24); return motionSettings;
    }

    private UIElement MotionTestCard()
    {
        var content = new StackPanel { Spacing = 14 };
        var heading = new Grid { ColumnSpacing = 14 };
        heading.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading.Children.Add(Text("体感测试", 17, true));
        motionCalibrate = new Button { Content = "校准体感" };
        motionCalibrate.Click += (_, _) => { controller.CalibrateMotion(); UpdateMotionUi(); };
        Grid.SetColumn(motionCalibrate, 1); heading.Children.Add(motionCalibrate); content.Children.Add(heading);
        content.Children.Add(Text("手柄六轴输入 · 指示转动速度，静置时应接近零。", 12, false, AppPalette.Muted));
        var steps = new StackPanel { Spacing = 10, Children = { Text("首次使用", 13, true) } };
        foreach (var (number, message) in new[] { ("1", "连接手柄后，转动手柄确认三轴有响应。"),
            ("2", "放稳桌面，点「校准体感」并静置约 2 秒。期间暂停震动，校准结果会保存。"),
            ("3", "在游戏、模拟器或 Steam 中开启体感瞄准，调整灵敏度和启用键。") }) {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new() { Width = new(22) }); row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            row.Children.Add(new Border { Width = 22, Height = 22, CornerRadius = new(11), Background = Brush("EEEEEE"),
                VerticalAlignment = VerticalAlignment.Top, Child = new TextBlock { Text = number, FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
            var copy = Text(message, 12, false, AppPalette.Muted); Grid.SetColumn(copy, 1); row.Children.Add(copy); steps.Children.Add(row);
        }
        motionFirstUse = new Border { Background = Brush(AppPalette.Page), CornerRadius = new(10), Padding = new(16), Child = steps };
        content.Children.Add(motionFirstUse);
        motionView = new(); content.Children.Add(motionView);
        motionProgress = new ProgressBar { Maximum = 1, Height = 4, Visibility = Visibility.Collapsed };
        motionMessage = Text("使用 Nintendo 或 PlayStation 输出时可检测六轴。", 12, false, AppPalette.Muted);
        motionMetrics = Text("", 11, false, AppPalette.Muted);
        ToolTipService.SetToolTip(motionMetrics, "统计真实有效的体感样本，不是虚拟手柄发送频率，也不代表端到端延迟。");
        motionNextStep = Text("", 12, false, AppPalette.Muted);
        motionSettingsLink = new HyperlinkButton { Content = "选择游戏输出", Padding = new(0), HorizontalAlignment = HorizontalAlignment.Left };
        motionSettingsLink.Click += (_, _) => OpenOutputSettings();
        content.Children.Add(motionProgress); content.Children.Add(motionMessage); content.Children.Add(motionMetrics); content.Children.Add(motionNextStep); content.Children.Add(motionSettingsLink);
        return Card(content, 22);
    }

    private void UpdateMotionUi()
    {
        UpdateMotionOptions(); UpdateMotionTest();
    }

    private void UpdateMotionOptions()
    {
        if (motionSettings is not null) motionSettings.Visibility = controller.Presentation.UsesBackend ? Visibility.Visible : Visibility.Collapsed;
        if (motionToggle is not null) {
            var requested = settings.RequestedOutput;
            syncingMotion = true;
            try { motionToggle.IsOn = settings.MotionEnabled(requested); }
            finally { syncingMotion = false; }
            motionToggle.Header = $"向 {requested.Name()} 提供六轴体感";
            motionToggle.IsEnabled = !controller.Info.IsActive && !ComponentsBusy;
            motionSupport!.Text = requested == GameOutputMode.Switch2Pro ?
                "部分游戏或模拟器只能识别按键和摇杆。如果测试页有体感读数，游戏里没有，请确认应用支持二代 Pro 的六轴。" :
                "可供支持 DualSense 的游戏或 Steam 使用。Steam Input 接管手柄后，可能影响游戏原生触觉。";
        }
        if (motionSettingHint is not null) motionSettingHint.Text = controller.Info.IsActive ?
            "结束当前连接后可调整体感开关。" : "首次使用建议到「手柄测试」静置校准。";
    }

    private void UpdateMotionTest()
    {
        if (motionMessage is null) return;
        bool enhanced = CurrentOutputMode != GameOutputMode.Xbox;
        bool motionEnabled = settings.MotionEnabled(CurrentOutputMode);
        var state = enhanced && motionEnabled && controller.Info.Phase == ConnectionPhase.Connected ? controller.Motion : null;
        motionMessage.Text = controller.Presentation.Fallback ? "本次使用 Xbox 360。断开后可在设置中重新检测 PlayStation 输出。" :
            controller.Info.Phase == ConnectionPhase.WaitingForInput ? "等待输入恢复。请操作按键或摇杆，必要时断开并重新连接。" :
            !enhanced ? "Xbox 360 不支持六轴。请在设置中选择 Switch 2 Pro 或 DualSense 后连接。" :
            !motionEnabled ? "体感输入已关闭，可在设置中开启后重新连接。" :
            !controller.Info.HasLink ? "连接手柄后，转动手柄即可检测。" : state?.Message ?? "正在准备体感输入…";
        motionView!.Update(state?.State);
        motionCalibrate!.IsEnabled = controller.Info.Phase == ConnectionPhase.Connected && state is { Receiving: true, Calibrating: false };
        motionCalibrate.Content = state?.Calibrating == true ? "正在校准…" : "校准体感";
        motionProgress!.Visibility = state?.Calibrating == true ? Visibility.Visible : Visibility.Collapsed;
        motionProgress.Value = state?.Progress ?? 0;
        var calibration = state switch {
            { CalibrationSaveFailed: true } => "校准已应用，保存失败。请检查文件权限。",
            { CalibrationSaving: true } => "校准已应用，正在保存…",
            { CalibrationSaved: true } => "已保存校准",
            { Calibrated: true } => "校准已应用，等待保存",
            _ => "尚未校准"
        };
        motionMetrics!.Text = state is { Receiving: true } ?
            $"体感采样 {state.Hertz:F0} Hz · {calibration}" : "";
        motionMetrics.Visibility = state?.Receiving == true ? Visibility.Visible : Visibility.Collapsed;
        motionFirstUse!.Visibility = enhanced && motionEnabled && state?.Calibrated != true ? Visibility.Visible : Visibility.Collapsed;
        string destination = CurrentOutputMode == GameOutputMode.Switch2Pro ? "游戏或模拟器" : "游戏／Steam";
        motionNextStep!.Text = state?.Calibrating == true ? "请保持静止；有晃动会重新等待。" :
            state is { Receiving: true, Calibrated: true } ? $"已准备好传递体感。请在{destination}中开启体感瞄准。" :
            state is { Receiving: true } ? $"三轴有响应后，可先静置校准，再到{destination}开启体感。" : state != null ? "转动手柄检查读数，仍无响应时请重新连接或查看诊断。" : "";
        motionNextStep.Visibility = motionNextStep.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        motionSettingsLink!.Visibility = !enhanced || !motionEnabled ? Visibility.Visible : Visibility.Collapsed;
    }
}
