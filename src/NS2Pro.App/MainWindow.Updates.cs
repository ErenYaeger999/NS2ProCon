using System.ComponentModel;
using System.Net.Http;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NS2Pro.App.Services;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private InfoBar? updateNotice;
    private Button? updateButton;
    private TextBlock? updateResult;
    private Task<UpdateCheckResult>? updateCheck;
    private readonly UpdateService updateService = new();
    private readonly CancellationTokenSource updateCancellation = new();
    private UpdateCheckResult? announcedUpdate;
    private UpdateCheckResult? InstallableUpdate => announcedUpdate is { InvalidAsset: false } ? announcedUpdate : null;
    private CancellationTokenSource? download;
    private bool installingUpdate;
    private readonly ProgressBar updateProgress = new() { Maximum = 100, Visibility = Visibility.Collapsed };
    private readonly Button installUpdate = new() { Content = "更新并重启应用" };
    private readonly HyperlinkButton showNewNotes = new() { Content = "查看更新内容", Padding = new(0, 5, 0, 5) };
    private Button? showHistory;
    private Button? cardUpdate;
    private static string UpdateCache => Path.Combine(AppSettings.DataDirectory, "Updates");
    private string updateMessage = "启动后自动检查正式版更新。";

    private InfoBar CreateUpdateNotice()
    {
        installUpdate.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        installUpdate.Click += async (_, _) => await UpdateClickedAsync();
        showNewNotes.Click += async (_, _) => await ShowUpdateNotesAsync();
        updateNotice = new InfoBar { IsOpen = false, IsClosable = true, Severity = InfoBarSeverity.Informational,
            Visibility = Visibility.Collapsed,
            ActionButton = installUpdate, Content = new StackPanel { Children = { showNewNotes, updateProgress } } };
        updateNotice.Closed += (_, _) => { updateNotice.Visibility = Visibility.Collapsed; SetUpdateBadge(false); };
        return updateNotice;
    }

    private void SetUpdateBadge(bool available)
    {
        var item = navigation.MenuItems.OfType<NavigationViewItem>().Single(entry => Equals(entry.Tag, "settings"));
        item.InfoBadge = available ? new InfoBadge() : null;
        ToolTipService.SetToolTip(item, available ? "设置与诊断 · 发现新版本" : "设置与诊断");
    }

    private static HyperlinkButton ReleaseLink() => new() {
        Content = "发布说明", NavigateUri = new Uri(UpdateService.ReleasesUrl), Padding = new(0, 6, 0, 6)
    };

    private UIElement UpdateSettingsCard()
    {
        updateButton = new Button { Content = "检查更新" };
        updateButton.Click += async (_, _) => await CheckUpdatesAsync();
        updateButton.IsEnabled = updateCheck is not { IsCompleted: false } && download is null;
        showHistory = new Button { Content = "更新日志", IsEnabled = download is null };
        showHistory.Click += async (_, _) => await ShowUpdateNotesAsync();
        cardUpdate = new Button { Content = installUpdate.Content, IsEnabled = installUpdate.IsEnabled,
            Visibility = InstallableUpdate is null ? Visibility.Collapsed : Visibility.Visible };
        cardUpdate.Click += async (_, _) => await UpdateClickedAsync();
        updateResult = Text(updateMessage, 12, false, AppPalette.Muted);
        return Card(new StackPanel { Spacing = 12, Children = {
            Text("版本更新", 17, true), Text($"当前版本 v{AppVersion}", 13),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { cardUpdate, updateButton, showHistory } },
            updateResult
        } }, 24);
    }

    private async Task CheckUpdatesAsync()
    {
        if (exiting || AppSettings.IsPreview || download is not null || updateCheck is { IsCompleted: false }) return;
        if (updateButton is not null) updateButton.IsEnabled = false;
        installUpdate.IsEnabled = false;
        if (cardUpdate is not null) cardUpdate.IsEnabled = false;
        updateMessage = "正在检查更新…";
        if (updateResult is not null) updateResult.Text = updateMessage;
        try {
            bool startup = updateCheck is null;
            updateCheck = Task.Run(() => {
                if (startup) VerifiedInstaller.CleanCache(UpdateCache);
                return updateService.CheckAsync(typeof(MainWindow).Assembly.GetName().Version!, updateCancellation.Token);
            });
            var result = await updateCheck;
            if (exiting) return;
            if (result.Detail is { } detail) AppLog.Write(result.State == UpdateCheckState.Unavailable ? "warn" : "info", "检查更新：" + detail);
            ShowUpdateResult(result);
        } catch (OperationCanceledException) when (updateCancellation.IsCancellationRequested) { }
        catch (Exception error) {
            AppLog.Write("warn", "检查更新未完成：" + error.Message);
            if (!exiting) ShowUpdateResult(new(UpdateCheckState.Unavailable));
        } finally {
            if (updateButton is not null) updateButton.IsEnabled = true;
            installUpdate.IsEnabled = true;
            if (cardUpdate is not null) cardUpdate.IsEnabled = true;
        }
    }

    private void ShowUpdateResult(UpdateCheckResult result)
    {
        bool newer = result.State == UpdateCheckState.Available;
        announcedUpdate = newer ? result : null;
        updateMessage = result.State switch {
            UpdateCheckState.Available when result.InvalidAsset => "此版本暂缺可验证的 Windows 安装包，可在更新日志中查看 GitHub 发布页。",
            UpdateCheckState.Available => $"可更新至 v{result.LatestVersion}，保留当前设置和驱动。",
            UpdateCheckState.Current => $"无需更新 · GitHub 最新正式版 v{result.LatestVersion}",
            _ => "暂时无法检查更新，请稍后重试。仍可查看本地更新日志。"
        };
        if (updateResult is not null) updateResult.Text = updateMessage;
        if (cardUpdate is not null) cardUpdate.Visibility = InstallableUpdate is null ? Visibility.Collapsed : Visibility.Visible;
        if (updateNotice is null) return;
        SetUpdateBadge(newer);
        if (!newer) {
            updateNotice.IsOpen = false; updateNotice.Visibility = Visibility.Collapsed;
            return;
        }
        updateNotice.Title = $"发现新版本 v{result.LatestVersion}";
        updateNotice.ActionButton = InstallableUpdate is null ? ReleaseLink() : installUpdate;
        updateNotice.Severity = InfoBarSeverity.Informational;
        updateNotice.Message = InstallableUpdate is null ? updateMessage :
            "从 GitHub 下载并校验，保留设置和驱动。";
        updateNotice.Visibility = Visibility.Visible;
        updateNotice.IsOpen = true;
    }

    private void ReportDownload(UpdateProgress progress)
    {
        bool known = progress.Total is > 0;
        updateProgress.IsIndeterminate = !known || progress.Verifying;
        if (known) updateProgress.Value = Math.Clamp(100d * progress.Received / progress.Total!.Value, 0, 100);
        string value = $"{progress.Received / 1048576d:F1} MB";
        updateNotice!.Message = progress.Verifying ? "正在校验安装包…" :
            known ? $"正在下载  {value} / {progress.Total / 1048576d:F1} MB  ·  {updateProgress.Value:F0}%" : "正在下载  " + value;
        if (updateResult is not null) updateResult.Text = updateNotice.Message;
    }

    private async Task UpdateClickedAsync()
    {
        if (exiting || installingUpdate || AppSettings.IsPreview || InstallableUpdate is not { } release || updateNotice is null) return;
        if (download is not null) { download.Cancel(); return; }
        if (ComponentsBusy) { await ShowInfoAsync("请稍后更新", "等待驱动或组件准备完成后再试。"); return; }
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(updateCancellation.Token);
        download = operation;
        updateNotice.IsClosable = false;
        updateNotice.Visibility = Visibility.Visible; updateNotice.IsOpen = true;
        updateNotice.Severity = InfoBarSeverity.Informational;
        installUpdate.Content = "取消下载";
        if (cardUpdate is not null) cardUpdate.Content = installUpdate.Content;
        if (updateButton is not null) updateButton.IsEnabled = false;
        showNewNotes.Visibility = Visibility.Collapsed;
        if (showHistory is not null) showHistory.IsEnabled = false;
        updateProgress.Visibility = Visibility.Visible; updateProgress.IsIndeterminate = true;
        updateNotice.Message = "正在获取安装包…";
        pageScroll.ChangeView(null, 0, null, true);
        string? failure = null;
        try {
            var progress = new Progress<UpdateProgress>(value => {
                if (download == operation && !installingUpdate && !exiting) ReportDownload(value);
            });
            using var installer = await Task.Run(() => updateService.DownloadAsync(release,
                typeof(MainWindow).Assembly.GetName().Version!, UpdateCache, progress, operation.Token));
            operation.Token.ThrowIfCancellationRequested();
            if (exiting) return;
            if (controller.Info.HasLink || controller.Info.Phase == ConnectionPhase.Connecting) {
                var answer = await ShowDialogAsync(new ContentDialog {
                    Title = "断开手柄并更新？", Content = "安装包已校验。更新时游戏会暂时失去手柄输入，请先保存游戏进度。",
                    PrimaryButtonText = "断开并更新", CloseButtonText = "稍后", DefaultButton = ContentDialogButton.Close
                });
                if (answer != ContentDialogResult.Primary) { operation.Cancel(); return; }
            }
            if (exiting || operation.IsCancellationRequested) return;
            if (ComponentsBusy) throw new InvalidOperationException("请等待驱动或组件准备完成后重试。");
            if (saveTimer.IsEnabled) SaveSettings();
            if (saveWarning.IsOpen) throw new InvalidOperationException("请先解决设置保存问题后再更新。");
            installingUpdate = true;
            navigation.IsEnabled = false;
            updateNotice.Message = "正在启动安装程序，如有系统权限提示，请确认后继续。";
            AppLog.Write("info", $"更新包 v{release.LatestVersion} 已通过 SHA-256 校验。");
            await Task.Run(() => UpdateInstall.StartAsync(installer));
            await ExitAsync(forUpdate: true);
        } catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception error) {
            failure = error switch {
                Win32Exception { NativeErrorCode: 1223 } => "已取消系统授权，当前版本可继续使用。",
                HttpRequestException or OperationCanceledException => "下载未完成，请检查网络后重试，或从发布页手动下载。",
                InvalidDataException or InvalidOperationException or TimeoutException => error.Message,
                IOException or UnauthorizedAccessException => "更新文件读写失败，请检查磁盘空间和目录权限。",
                _ => "安装程序启动失败，请重试或从发布页手动下载。"
            };
            AppLog.Write("warn", $"更新未完成（{error.GetType().Name}）：{failure}");
        } finally {
            download = null;
            installingUpdate = false;
            if (!exiting) {
                navigation.IsEnabled = true;
                updateProgress.Visibility = Visibility.Collapsed;
                updateNotice.IsClosable = true;
                installUpdate.Content = "更新并重启应用";
                if (cardUpdate is not null) cardUpdate.Content = installUpdate.Content;
                if (updateButton is not null) updateButton.IsEnabled = true;
                showNewNotes.Visibility = Visibility.Visible;
                if (showHistory is not null) showHistory.IsEnabled = true;
                updateNotice.Severity = failure is null ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
                updateMessage = failure ?? "更新已取消，可稍后再试。";
                updateNotice.Message = updateMessage;
                if (updateResult is not null) updateResult.Text = updateMessage;
            }
        }
    }
}
