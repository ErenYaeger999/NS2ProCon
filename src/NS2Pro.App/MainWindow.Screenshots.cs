using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NS2Pro.App.Services;
using System.Diagnostics;
using Windows.Storage.Pickers;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private readonly ScreenshotService screenshots;
    private FrameworkElement? screenshotCard;
    private TextBlock? screenshotStatus, screenshotMapping;
    private Button? testScreenshot;
    private ScreenshotResult? lastScreenshot;

    private bool ScreenshotKeyEnabled() => !AppSettings.IsPreview && settings.Screenshots.AppliesTo(controller.ActiveOutputMode);
    private void OnScreenshotKey() => screenshots.RequestShot(settings.Screenshots);

    private void ReportScreenshot(ScreenshotResult result)
    {
        if (exiting) return;
        lastScreenshot = result;
        if (result.Test && testScreenshot is not null) testScreenshot.IsEnabled = true;
        if (!result.Test && result.Saved && settings.Screenshots.Vibration) controller.ConfirmScreenshot();
        if (!result.Test && !result.Saved) tray?.ShowScreenshotError(result.Message);
        ShowScreenshotStatus(result.Message, !result.Saved);
    }

    private void ShowScreenshotStatus(string message, bool failed = false)
    {
        if (screenshotStatus is null) return;
        screenshotStatus.Text = message;
        screenshotStatus.Foreground = Brush(failed ? AppPalette.AccentText : AppPalette.Muted);
    }

    private void RefreshScreenshotMapping()
    {
        if (screenshotMapping is null) return;
        var options = settings.Screenshots;
        var mode = CurrentOutputMode;
        screenshotMapping.Text = options.AppliesTo(mode)
            ? options.WholeMonitor ? "保存当前窗口所在显示器的画面" : "保存当前窗口的画面"
            : mode == GameOutputMode.Switch2Pro ? "交给游戏或模拟器处理" : "仅检测按键，未启用本机截图";
    }

    private FrameworkElement ScreenshotMappingRow()
    {
        screenshotMapping = Text("", 13, false, AppPalette.Muted);
        var change = new HyperlinkButton { Content = "截图设置", Padding = new(0) };
        change.Click += (_, _) => {
            SelectPage("settings");
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => {
                if (selectedPage == "settings") screenshotCard?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
            });
        };
        return Card(ConnectionRow(new StackPanel { Spacing = 4, Children = { Text("截图键", 16, true), screenshotMapping } }, change), 18);
    }

    private FrameworkElement ScreenshotCard()
    {
        var options = settings.Screenshots;
        var enabled = new ToggleSwitch { IsOn = options.Enabled, OnContent = "已开启", OffContent = "已关闭", MinWidth = 0 };
        AutomationProperties.SetName(enabled, "用手柄截图键保存 PNG");
        var scope = new ComboBox { Header = "截图范围", HorizontalAlignment = HorizontalAlignment.Stretch,
            Items = { "当前窗口", "当前窗口所在的整个显示器" }, SelectedIndex = options.WholeMonitor ? 1 : 0 };
        var nintendo = new ComboBox { Header = "Nintendo 输出时", HorizontalAlignment = HorizontalAlignment.Stretch,
            Items = { "交给游戏或模拟器处理", "保存到电脑，不再传给游戏" }, SelectedIndex = options.NintendoPassthrough ? 0 : 1 };
        var hint = Text("", 13, false, AppPalette.Muted);
        var path = Text("", 14);
        path.IsTextSelectionEnabled = true;
        var change = new Button { Content = "更改位置" };
        var open = new Button { Content = "打开文件夹" };
        var reset = new HyperlinkButton { Content = "恢复默认", Padding = new(0) };
        var sound = new CheckBox { Content = "提示音", IsChecked = options.Sound, MinWidth = 0 };
        var haptics = new CheckBox { Content = "轻震动", IsChecked = options.Vibration, MinWidth = 0 };
        ToolTipService.SetToolTip(haptics, "保存成功后轻震一次。关闭震动或正在接收游戏震动时跳过。");
        testScreenshot = new Button { Content = "试截本窗口" };
        screenshotStatus = Text("", 12, false, AppPalette.Muted);
        AutomationProperties.SetLiveSetting(screenshotStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        ShowScreenshotStatus(lastScreenshot?.Message ?? "试截仅保存连接器窗口，无需连接手柄。", lastScreenshot?.Saved == false);
        var folderBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { change, open, reset } };
        var feedback = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { sound, haptics } };
        var range = Columns(scope, nintendo, 1, 1);
        var header = new StackPanel { Spacing = 4, Children = { Text("手柄截图", 17, true), hint } };
        var body = new StackPanel { Spacing = 14, Children = {
            ConnectionRow(header,enabled), range,
            new StackPanel { Spacing = 5, Children = { Text("保存位置", 13, true), path, folderBar } },
            new Border { Background = Brush(AppPalette.Border), Height = 1 },
            ConnectionRow(feedback, testScreenshot), screenshotStatus
        } };
        void Refresh()
        {
            options = settings.Screenshots;
            scope.IsEnabled = nintendo.IsEnabled = enabled.IsOn;
            hint.Text = !options.Enabled ? "本机截图已关闭。Nintendo 模式仍会把截图键传给游戏。" :
                options.WholeMonitor ? "按一下保存一张 PNG，画面会包含同屏的其他窗口与通知。" :
                "按一下截图键，保存当前窗口的 PNG 图片。长按不会连拍。";
            try { path.Text = ScreenshotStorage.Resolve(options.Folder); }
            catch (Exception) { path.Text = "保存位置无效，请重新选择。"; }
            reset.Visibility = string.IsNullOrEmpty(options.Folder) ? Visibility.Collapsed : Visibility.Visible;
            RefreshScreenshotMapping();
        }
        void Update(ScreenshotOptions next)
        {
            settings.Screenshots = next;
            SaveSettings();
            Refresh();
        }
        enabled.Toggled += (_, _) => Update(options with { Enabled = enabled.IsOn });
        scope.SelectionChanged += (_, _) => Update(options with { WholeMonitor = scope.SelectedIndex == 1 });
        nintendo.SelectionChanged += (_, _) => Update(options with { NintendoPassthrough = nintendo.SelectedIndex == 0 });
        sound.Click += (_, _) => Update(options with { Sound = sound.IsChecked == true });
        haptics.Click += (_, _) => Update(options with { Vibration = haptics.IsChecked == true });

        async Task ChangeFolder(bool useDefault)
        {
            folderBar.IsHitTestVisible = false;
            try {
                string selected = "";
                if (!useDefault) {
                    var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
                    picker.FileTypeFilter.Add("*");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                    var result = await picker.PickSingleFolderAsync();
                    if (result is null || exiting) return;
                    if (string.IsNullOrWhiteSpace(result.Path)) throw new DirectoryNotFoundException();
                    selected = result.Path;
                }
                await Task.Run(() => ScreenshotStorage.CheckWritable(selected));
                if (exiting) return;
                Update(options with { Folder = selected });
                ShowScreenshotStatus("文件夹可写，下一张截图会保存到这里。");
            } catch (Exception) { ShowScreenshotStatus("无法写入所选文件夹，已保留原保存位置。", true); }
            finally { folderBar.IsHitTestVisible = true; }
        }
        change.Click += async (_, _) => await ChangeFolder(false);
        reset.Click += async (_, _) => await ChangeFolder(true);
        open.Click += async (_, _) => {
            try {
                string folder = options.Folder;
                string dir = await Task.Run(() => ScreenshotStorage.GetDirectory(folder));
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            } catch (Exception) { ShowScreenshotStatus("无法打开保存位置，请重新选择文件夹。", true); }
        };
        testScreenshot.Click += (_, _) => {
            testScreenshot.IsEnabled = false;
            ShowScreenshotStatus("正在试截连接器窗口…");
            screenshots.RequestShot(settings.Screenshots, WinRT.Interop.WindowNative.GetWindowHandle(this));
        };
        Refresh();
        return screenshotCard = Card(body,24);
    }
}
