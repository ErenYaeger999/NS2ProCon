using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NS2Pro.App.Services;
using NS2Pro.Core;
using Windows.System;

namespace NS2Pro.App.Controls;

public sealed class ConnectionGuideView : UserControl
{
    private readonly ControllerService controller;
    private EnvironmentReport? report;
    private readonly StackPanel checks = new() { Spacing = 8 };
    private readonly Expander details = new() { HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock environmentStatus = Label("正在检查电脑…", 13, true);
    private readonly TextBlock operation = Label("", 13);
    private readonly TextBlock connectionStatus = Label("", 14);
    private readonly TextBlock outputHelp = Label("", 13);
    private readonly Button refresh = new() { Content = "重新检查" };
    private readonly Button driver = new() { Content = "安装通用驱动" };
    private readonly Button repair = new() { Content = "检查增强模式" };
    private readonly Button bluetooth = new() { Content = "打开蓝牙设置" };
    private readonly Button start = new() { Content = "开始连接", Height = 40, IsEnabled = false };
    private readonly Button stop = new() { Content = "取消连接", Height = 40 };
    private readonly Button test = new() { Content = "手柄测试", Height = 40 };
    private readonly Button sync = SyncHint.LocationButton();
    private readonly Button discover = new() { Content = "更换手柄" };
    private bool checking, installing;
    private Task? environmentCheck;
    private (EnvironmentReport?, GameOutputMode, EnhancementStatus)? displayed;
    public event Action? InitialCheckCompleted;
    internal Func<Task<EnvironmentReport>> CheckEnvironment { get; set; } = () => PrerequisiteService.CheckAsync();

    public ConnectionGuideView(ControllerService controller, Action openTest, Action openSettings,
        Func<Task> startConnection, Func<Task> replaceController)
    {
        this.controller = controller;
        details.Content = checks; details.Header = environmentStatus;
        var summary = new Grid { ColumnSpacing = 10 };
        summary.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        summary.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        refresh.VerticalAlignment = VerticalAlignment.Top; refresh.Margin = new(0, 6, 0, 0);
        Grid.SetColumn(refresh, 1); summary.Children.Add(details); summary.Children.Add(refresh);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { bluetooth, driver, repair } };
        actions.SizeChanged += (_, e) => actions.Orientation = e.NewSize.Width < 350 ? Orientation.Vertical : Orientation.Horizontal;
        var env = new StackPanel { Spacing = 10, Children = { summary, actions, operation } };
        start.Style = test.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        var steps = new StackPanel { Spacing = 12, Children = {
            Label("无线连接到 PC", 19, true, AppPalette.Text), connectionStatus,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { start, test, stop, sync } },
            outputHelp
        } };
        var tips = new StackPanel { Spacing = 10, Children = {
            Label("保持手柄靠近电脑，关闭正在使用它的其他连接工具。无需在 Windows 中手动配对。", 13),
            Label("更换时请仅让新手柄广播。收到输入后才会记住新地址。", 13), discover
        } };
        Content = new StackPanel { Spacing = 14, Children = { env, Card(steps),
            new Expander { Header = "没有找到手柄？", Content = tips, HorizontalAlignment = HorizontalAlignment.Stretch } } };
        bluetooth.Click += async (_, _) => {
            try { if (!await Launcher.LaunchUriAsync(new Uri("ms-settings:bluetooth"))) ShowOperation("请在 Windows 设置中打开蓝牙。"); }
            catch (Exception e) { ShowOperation(e.Message); }
        };
        refresh.Click += async (_, _) => await RefreshEnvironmentAsync();
        driver.Click += async (_, _) => await InstallDriverAsync();
        repair.Click += (_, _) => openSettings();
        discover.Click += async (_, _) => await replaceController();
        start.Click += async (_, _) => {
            try { await startConnection(); } catch (Exception error) { ShowOperation(error.Message); }
        };
        test.Click += (_, _) => openTest();
        stop.Click += async (_, _) => {
            try { await controller.StopAsync(); } catch (Exception error) { ShowOperation(error.Message); }
        };
        ToolTipService.SetToolTip(driver, "安装 ViGEmBus 需要管理员确认，完成后可能需要重启。");
        Update();
    }

    private void ShowOperation(string message)
    {
        operation.Text = message;
        operation.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    internal async Task InstallDriverAsync()
    {
        if (installing || controller.Info.IsActive || controller.Presentation.Enhancement.Busy || AppSettings.IsPreview) return;
        if (environmentCheck is { IsCompleted: false } check) await check;
        if (installing || controller.Info.IsActive || controller.Presentation.Enhancement.Busy || report?.Driver.Remedy != ConnectionRemedy.Driver) return;
        installing = true;
        string message;
        try {
            ShowOperation("正在等待 Windows 驱动安装器…");
            Update();
            message = await PrerequisiteService.InstallDriverAsync();
        } catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223) {
            message = "已取消安装，需要时可再次安装驱动。";
        } catch (Exception error) {
            message = error is FileNotFoundException or DirectoryNotFoundException ? "未找到随包驱动，请重新运行完整安装包。" : error.Message;
        } finally { installing = false; }
        await RefreshEnvironmentAsync();
        ShowOperation(message);
    }

    public Task RefreshEnvironmentAsync() => installing ? Task.CompletedTask :
        environmentCheck is { IsCompleted: false } ? environmentCheck : environmentCheck = CheckAsync();

    private async Task CheckAsync()
    {
        checking = true; report = null; displayed = null; ShowOperation(""); Update();
        try {
            report = await CheckEnvironment();
            if (controller.Info is { Phase: ConnectionPhase.Error } error &&
                (error.Remedy == ConnectionRemedy.Bluetooth && report.Bluetooth.Ready ||
                error.Remedy is ConnectionRemedy.Driver or ConnectionRemedy.Restart && report.Driver.Ready))
                await controller.ClearErrorAsync(error);
        } catch (Exception error) { ShowOperation("检查未完成，请重试。" + error.Message); }
        finally { checking = false; displayed = null; Update(); InitialCheckCompleted?.Invoke(); }
    }

    public void Update()
    {
        var state = controller.Presentation;
        var info = state.Info;
        bool preferred = state.Requested == GameOutputMode.DualSenseExperimental;
        bool usable = report?.CanConnect(state.Requested, state.Enhancement) == true;
        bool busy = installing || PrerequisiteService.Installing || state.Enhancement.Busy;
        bool failed = report != null && !usable;
        var key = (report, state.Requested, state.Enhancement);
        if (displayed != key) {
            displayed = key;
            checks.Children.Clear();
            environmentStatus.Text = report is null ? checking ? "正在检查电脑…" : "等待重新检查" :
                !report.System.Ready ? report.System.Detail : !report.Bluetooth.Ready ? report.Bluetooth.Detail :
                failed ? (preferred ? "增强不可用，" : "") + report.Driver.Detail :
                preferred && state.Enhancement.Ready ? "✓  蓝牙和增强后端已就绪，连接时验证输出" :
                preferred && state.Enhancement.Phase == EnhancementPhase.Unchecked ? "蓝牙已就绪，连接时检测增强输出" :
                preferred ? "✓  通用输出可用，增强未就绪" : "✓  Windows、蓝牙和通用驱动均已就绪";
            environmentStatus.Foreground = Brush(failed ? "925617" : usable ? "146C48" : AppPalette.Muted);
            if (report is not null) foreach (var item in report.Items)
                checks.Children.Add(Label((item.Ready ? "✓  " : "○  ") + item.Name + " · " + item.Detail, 13));
            if (preferred) checks.Children.Add(Label("增强输出 · " + state.Enhancement.Message, 13));
            details.IsExpanded = false;
        }
        driver.Visibility = report?.Driver.Remedy == ConnectionRemedy.Driver && (!preferred || !state.Enhancement.Ready) ? Visibility.Visible : Visibility.Collapsed;
        repair.Visibility = preferred && !state.Enhancement.Ready ? Visibility.Visible : Visibility.Collapsed;
        bluetooth.Visibility = report?.Bluetooth.Ready == false ? Visibility.Visible : Visibility.Collapsed;
        refresh.IsEnabled = !checking && !busy;
        driver.IsEnabled = !info.IsActive && !busy && !AppSettings.IsPreview;
        start.IsEnabled = !checking && usable && info.CanStart && !busy;
        start.Visibility = info.IsActive ? Visibility.Collapsed : Visibility.Visible;
        start.Content = info.Phase == ConnectionPhase.Error ? "重试连接" : "开始连接";
        stop.Visibility = info.IsActive ? Visibility.Visible : Visibility.Collapsed;
        stop.IsEnabled = info.CanStop; stop.Content = info.ActionText;
        test.Visibility = state.Connected ? Visibility.Visible : Visibility.Collapsed;
        sync.Visibility = info.HasLink || info.Phase == ConnectionPhase.Stopping ? Visibility.Collapsed : Visibility.Visible;
        discover.IsEnabled = !busy && (info.CanStart || info.Phase == ConnectionPhase.Searching);
        connectionStatus.Text = state.Connected ? "✓  已收到输入。回到 NS2 前先断开 PC，再按 HOME。" :
            info.Phase == ConnectionPhase.Idle ? "1   拔掉 USB 线，点击「开始连接」。\n2   长按顶部 SYNC 小圆键，直到指示灯循环闪烁。" : info.Message;
        outputHelp.Text = state.OutputTitle + " · " + state.OutputLabel +
            (state.Enhanced ? "，游戏可能显示 PS 图标。" : state.Fallback ? "，已保留增强偏好。" : "。") +
            (driver.Visibility == Visibility.Visible ? " 安装驱动需管理员确认，可能需要重启。" : " 连接后可在手柄测试中检查按键和摇杆。");
    }

    private static Border Card(UIElement child) => new() { Background = Brush("FFFFFF"), BorderBrush = Brush(AppPalette.Border), BorderThickness = new(1), CornerRadius = new(16), Padding = new(22), Child = child };
    private static TextBlock Label(string text, double size, bool bold = false, string color = AppPalette.Muted) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Brush(color), FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
    private static SolidColorBrush Brush(string hex) => new(ColorHelper.FromArgb(255, Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16)));
}
