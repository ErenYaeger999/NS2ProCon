using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NS2Pro.App.Services;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private async Task ShowUpdateNotesAsync()
    {
        if (exiting || download is not null) return;
        var release = announcedUpdate;
        var versions = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(versions, "选择版本");
        var entries = new List<string>();
        if (release is not null) {
            versions.Items.Add($"v{release.LatestVersion}    新版本");
            entries.Add(release.Notes ?? "正在获取本次更新内容…");
        }
        foreach (var note in UpdateNotes.History) {
            string current = note.Version == AppVersion ? "    当前版本" : "";
            versions.Items.Add($"v{note.Version}{current}    ·    {note.Date}");
            entries.Add(note.Text);
        }
        if (entries.Count == 0) {
            versions.Items.Add($"v{AppVersion}    当前版本");
            entries.Add("本地没有可用的更新日志，请在 GitHub 查看发布说明。");
        }

        var body = Text("");
        body.LineHeight = 22;
        body.IsTextSelectionEnabled = true;
        var scroll = new ScrollViewer {
            MaxHeight = 340, Content = body, Padding = new(0, 0, 12, 0),
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        void Display()
        {
            if (versions.SelectedIndex < 0) return;
            body.Text = entries[versions.SelectedIndex];
            scroll.ChangeView(null, 0, null, true);
        }
        versions.SelectionChanged += (_, _) => Display();
        versions.SelectedIndex = 0;
        Display();
        var link = ReleaseLink();
        link.Content = "在 GitHub 查看最新发布说明";
        var dialog = new ContentDialog {
            Title = "更新日志", CloseButtonText = "关闭",
            Content = new StackPanel { Spacing = 14, Children = { versions, scroll, link } }
        };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(updateCancellation.Token);
        async Task LoadMissingNotesAsync(UpdateCheckResult pending)
        {
            var notes = await updateService.ReadTaggedNotesAsync(pending, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            entries[0] = notes ?? "暂时无法获取本次更新内容。可打开 GitHub 发布页，或切换版本查看本地更新日志。";
            if (versions.SelectedIndex == 0) Display();
            if (notes is not null && ReferenceEquals(announcedUpdate, pending))
                announcedUpdate = pending with { Notes = notes };
        }
        if (release is { Notes: null }) _ = LoadMissingNotesAsync(release);
        await ShowDialogAsync(dialog);
        cancel.Cancel();
    }
}
