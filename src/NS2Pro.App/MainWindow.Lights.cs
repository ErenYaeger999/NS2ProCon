using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NS2Pro.App.Controls;
using NS2Pro.App.Services;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private ToggleSwitch? playerLightsToggle;
    private TextBlock? playerLightsHint;

    private UIElement PlayerLightsCard()
    {
        playerLightsToggle = new ToggleSwitch {
            Header = "连接 PC 后四灯全亮",
            OnContent = "四灯常亮",
            OffContent = "手柄默认闪烁",
            IsOn = settings.AllPlayerLightsEnabled
        };
        playerLightsToggle.Toggled += (_, _) => {
            if (controller.Info.IsActive) {
                playerLightsToggle.IsOn = settings.AllPlayerLightsEnabled;
                return;
            }
            settings.AllPlayerLightsEnabled = playerLightsToggle.IsOn;
            SaveSettings();
            UpdatePlayerLightsUi();
        };

        playerLightsHint = Text("", 12, false, AppPalette.Muted);
        var content = new StackPanel {
            Spacing = 12,
            Children = {
                Text("手柄指示灯", 17, true),
                playerLightsToggle,
                Text("默认在连接 PC 后关闭闪烁并点亮四颗指示灯；关闭此选项可恢复手柄默认闪烁。不会修改固件或 NS2 配对。", 12, false, AppPalette.Muted),
                playerLightsHint
            }
        };
        return Card(content, 24);
    }

    private void UpdatePlayerLightsUi()
    {
        if (playerLightsToggle is not null) {
            playerLightsToggle.IsEnabled = !controller.Info.IsActive && !AppSettings.IsPreview;
            playerLightsToggle.IsOn = settings.AllPlayerLightsEnabled;
        }
        if (playerLightsHint is not null) {
            playerLightsHint.Text = controller.Info.IsActive ?
                "本次连接使用连接时的灯光设置；修改后请断开并重新连接。" :
                settings.AllPlayerLightsEnabled ? "已开启：下次连接后会尝试四灯常亮。" : "已关闭：下次连接保留手柄默认闪烁。";
        }
    }
}
