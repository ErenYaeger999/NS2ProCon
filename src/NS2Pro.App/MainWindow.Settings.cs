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
    private FrameworkElement? diagnosticsCard;
    private TextBlock? environmentResult;
    private const string CheckPrompt = "检查 Windows、蓝牙和当前手柄类型使用的组件。";
    private void ClearEnvironmentResult()
    {
        if (environmentResult is not null) environmentResult.Text = CheckPrompt;
    }
    private void BuildSettingsPage()
    {
        title.Text = "设置与诊断"; subtitle.Text = "选择游戏输出，设置截图、体感和震动。";
        page.Children.Add(updateNotice!);
        page.Children.Add(OutputSettingsCard());
        page.Children.Add(ScreenshotCard());
        page.Children.Add(MotionSettingsCard());
        page.Children.Add(RumbleSettingsCard());
        var behavior = new StackPanel { Spacing = 18, Children = { Text("运行方式", 17, true) } };
        var trayToggle = new ToggleSwitch { Header = "关闭窗口后继续在后台运行", OnContent = "缩至托盘，保持连接", OffContent = "关闭窗口即断开并退出", IsOn = settings.CloseToTray };
        trayToggle.Toggled += (_, _) => { settings.CloseToTray = trayToggle.IsOn; SaveSettings(); };
        var auto = new ToggleSwitch { Header = "启动应用时开始等待手柄", OnContent = SyncHint.ForText(Text("等待 SYNC 广播")), OffContent = "手动点击连接", IsOn = settings.AutoStartConnection };
        auto.Toggled += (_, _) => { settings.AutoStartConnection = auto.IsOn; SaveSettings(); };
        behavior.Children.Add(trayToggle); behavior.Children.Add(auto);
        behavior.Children.Add(Text("需要保持连接时，也可使用窗口的最小化按钮。后台运行开启后，可从托盘菜单完全退出。", 12, false, AppPalette.Muted));
        page.Children.Add(Card(behavior, 24));
        page.Children.Add(UpdateSettingsCard());
        var advanced = new StackPanel { Spacing = 14, Children = {
            Text("下方地址只用于 Pro 手柄。Joy-Con 2 会单独记住左右两只，要重新选择请在总览点「更换手柄」。", 12, false, AppPalette.Muted) } };
        var target = new TextBox { Header = "指定 Pro 手柄蓝牙地址", Text = settings.LastControllerAddress, PlaceholderText = "留空时自动发现正在等待配对的 Pro 手柄",
            Description = SyncHint.ForText(Text("长按 SYNC，让手柄进入配对广播状态。", 12, false, AppPalette.Muted)) };
        addressEditor = target; addressDirty = false;
        var addressStatus = Text("", 12, false, AppPalette.Muted); addressStatus.Visibility = Visibility.Collapsed;
        var apply = new Button { Content = "保存手柄地址", IsEnabled = false };
        target.TextChanged += (_, _) => {
            if (updatingAddress) return;
            addressDirty = true; apply.IsEnabled = true; addressStatus.Visibility = Visibility.Collapsed;
        };
        apply.Click += (_, _) => {
            var text = target.Text.Trim().ToUpperInvariant();
            if (text.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(text, "^([0-9A-F]{2}:){5}[0-9A-F]{2}$")) {
                addressStatus.Text = "请使用 AA:BB:CC:DD:EE:FF 格式，或留空以发现新手柄。";
                addressStatus.Foreground = Brush(AppPalette.AccentText); addressStatus.Visibility = Visibility.Visible; return;
            }
            try { settings.SaveAddress(text); ClearSaveWarning(); }
            catch (Exception error) {
                ShowSaveWarning(error); addressStatus.Text = "保存失败。原地址未更改，请检查设置文件后重试。";
                addressStatus.Foreground = Brush("925617"); addressStatus.Visibility = Visibility.Visible; return;
            }
            addressDirty = false; RefreshAddressEditor(); apply.IsEnabled = false;
            addressStatus.Text = "已保存，下次查找手柄时生效。";
            addressStatus.Foreground = Brush(AppPalette.Muted); addressStatus.Visibility = Visibility.Visible;
        };
        advanced.Children.Add(target); advanced.Children.Add(apply); advanced.Children.Add(addressStatus);
        page.Children.Add(new Expander { Header = "高级连接选项", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = advanced });
        var diagnostics = new StackPanel { Spacing = 14, Children = { Text("连接诊断", 17, true) } };
        var result = environmentResult = Text(CheckPrompt, 12, false, AppPalette.Muted);
        var check = new Button { Content = "检查运行环境" };
        check.Click += async (_, _) => {
            check.IsEnabled = false;
            var requested = settings.RequestedOutput;
            result.Text = "正在检查 " + requested.Name() + " 的连接环境…";
            try {
                var report = await PrerequisiteService.CheckAsync(requested);
                if (requested != settings.RequestedOutput) return;
                // Reuse known attachment errors. Diagnostics must never create a virtual audio endpoint.
                if (UsesViiper && enhancement.Status.Phase == EnhancementPhase.Unchecked &&
                    !controller.Info.IsActive && !ComponentsBusy && !AppSettings.IsPreview)
                    await PrepareEnhancementAsync();
                if (requested != settings.RequestedOutput) return;
                var state = controller.Presentation;
                result.Text = state.OutputSummary + "\n" +
                    string.Join("\n", report.ItemsFor(state).Select(item => (item.Ready ? "✓ " : "○ ") + item.Name + " · " + item.Detail));
                AppLog.Write("info", result.Text);
            } catch (Exception error) { if (requested == settings.RequestedOutput) result.Text = error.Message; AppLog.Write("error", error.Message); }
            finally { check.IsEnabled = true; }
        };
        var logs = new Button { Content = "打开日志文件夹" };
        logs.Click += (_, _) => {
            try { Directory.CreateDirectory(AppSettings.DataDirectory); Process.Start(new ProcessStartInfo(AppSettings.DataDirectory) { UseShellExecute = true }); }
            catch (Exception error) { result.Text = "未能打开日志文件夹：" + error.Message; }
        };
        var copy = new Button { Content = "复制诊断信息" };
        copy.Click += async (_, _) => {
            copy.IsEnabled = false;
            try {
                var package = new DataPackage();
                package.SetText(await DiagnosticService.CollectAsync(settings, controller, enhancement, logLines.ToArray()));
                Clipboard.SetContent(package); result.Text = "诊断信息已复制";
            } catch (Exception error) { result.Text = "未能复制诊断信息：" + error.Message; }
            finally { copy.IsEnabled = true; }
        };
        var export = new Button { Content = "导出诊断文件" };
        export.Click += async (_, _) => {
            export.IsEnabled = false;
            try {
                var picker = new FileSavePicker { SuggestedFileName = "NS2Pro-诊断-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") };
                picker.FileTypeChoices.Add("诊断文本", new List<string> { ".txt" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                var file = await picker.PickSaveFileAsync();
                if (file is not null) { await Windows.Storage.FileIO.WriteTextAsync(file,
                    await DiagnosticService.CollectAsync(settings, controller, enhancement, logLines.ToArray())); result.Text = "诊断文件已保存，已隐藏用户目录和手柄地址。"; }
            } catch (Exception error) { result.Text = "未能导出诊断文件：" + error.Message; }
            finally { export.IsEnabled = true; }
        };
        var tools = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 4, ItemWidth = 150, ItemHeight = 44 };
        foreach (var tool in new[] { check, logs, copy, export }) { tool.Margin = new(0, 0, 8, 8); tools.Children.Add(tool); }
        diagnostics.Children.Add(tools);
        diagnostics.Children.Add(result); logBox.Text = string.Join(Environment.NewLine, logLines); diagnostics.Children.Add(logBox);
        diagnosticsCard = Card(diagnostics, 24); page.Children.Add(diagnosticsCard);
        page.Children.Add(Text("支持按键、摇杆、电量、充电状态及通用游戏震动。PlayStation 和 Nintendo 支持六轴输入，需游戏支持。暂不支持手柄耳机音频。", 12, false, AppPalette.Muted));
    }

    private void RefreshAddressEditor()
    {
        if (addressEditor is null || addressDirty || addressEditor.Text == settings.LastControllerAddress) return;
        updatingAddress = true;
        try { addressEditor.Text = settings.LastControllerAddress; }
        finally { updatingAddress = false; }
    }
}
