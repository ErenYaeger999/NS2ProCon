using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using NS2Pro.App.Services;
using NS2Pro.Core;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private HighRateView? highRateView;

    internal sealed class HighRateView
    {
        private const string Title = "高回报率（实验）";
        private const string Detail = "尝试将蓝牙连接间隔缩短至 7.5 ms，实际回报率取决于手柄和蓝牙适配器。可能影响其他蓝牙设备。断开连接后可更改。";
        private readonly MainWindow owner;
        private readonly bool supported;
        private bool updating;
        public Grid View { get; }
        public ToggleSwitch Toggle { get; } = new() { Name = "HighReportRate", OnContent = "开", OffContent = "关",
            MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        public TextBlock Status { get; } = Text("", 12, false, AppPalette.Muted);

        public HighRateView(MainWindow owner, bool supported)
        {
            this.owner = owner;
            this.supported = supported;
            Status.Name = "HighRateStatus";
            View = ConnectionRow(new StackPanel { Spacing = 2, Children = { Text(Title, 14, true), Status } }, Toggle);
            AutomationProperties.SetName(Toggle, Title);
            AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
            if (supported) ToolTipService.SetToolTip(Toggle, Detail);
            Refresh(owner.controller.Info, owner.controller.HighRateStatus);
            Toggle.Toggled += (_, _) => {
                if (updating) return;
                // A tray connection can start before its status reaches the UI dispatcher.
                if (supported && Toggle.IsEnabled && !owner.exiting && owner.controller.Info.CanStart &&
                    owner.settings.HighReportRate != Toggle.IsOn) {
                    owner.settings.HighReportRate = Toggle.IsOn;
                    owner.SaveSettings();
                }
                Refresh(owner.controller.Info, owner.controller.HighRateStatus);
            };
        }

        public void Refresh(ConnectionInfo info, string status)
        {
            // A fallback changes the current connection, never the saved preference.
            bool pair = owner.settings.Grip == ControllerGrip.JoyPair;
            bool requested = supported && !pair && owner.settings.HighReportRate;
            Toggle.IsEnabled = supported && !pair && info.CanStart && !owner.exiting;
            if (Toggle.IsOn != requested) {
                updating = true;
                try { Toggle.IsOn = requested; }
                finally { updating = false; }
            }
            string message = pair ? "Joy-Con 2 使用标准蓝牙间隔，回报率显示两只手柄合计值。" :
                !supported ? "当前系统不支持调整蓝牙连接间隔，使用标准模式。" :
                info.CanStart ? "尝试将蓝牙间隔缩短至 7.5 ms，可能增加耗电。未提速或不稳定时自动回退。" :
                info.Phase == ConnectionPhase.Stopping ? "正在断开，断开后可更改。" :
                !string.IsNullOrWhiteSpace(status) ? status :
                requested && !info.HasLink ? "连接后先测量标准回报率，再尝试提速。" :
                "本次使用标准模式。断开连接后可更改。";
            if (Status.Text == message) return;
            Status.Text = message;
            AutomationProperties.SetHelpText(Toggle, supported ? message + " " + Detail : message);
        }
    }
}
