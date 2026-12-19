using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NS2Pro.App.Controls;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private ConnectionGuideView? connectionGuide;
    private void BuildSetupPage()
    {
        title.Text = "连接指南"; subtitle.Text = "检查环境后，用 SYNC 连接。无需在 Windows 中手动配对。";
        connectionGuide = new ConnectionGuideView(controller, () => OpenTest(), OpenOutputSettings, BeginConnectionAsync, ReplaceControllerAsync, GripSelector());
        connectionGuide.InitialCheckCompleted += () => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
            if (selectedPage != "setup") return;
            if (navigation.SelectedItem is NavigationViewItem item) item.Focus(FocusState.Programmatic);
            pageScroll.ChangeView(null, 0, null, true);
        });
        page.Children.Add(connectionGuide);
    }
}
