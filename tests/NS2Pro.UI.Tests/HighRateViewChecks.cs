using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using NS2Pro.App;
using NS2Pro.App.Services;

internal static partial class Program
{
    private static async Task CheckHighRateViewAsync(MainWindow window, ControllerService controller, AppSettings settings)
    {
        if (!AppSettings.IsPreview || controller.Info.IsActive) throw new Exception("Expected an idle preview session");
        if (new AppSettings().HighReportRate || AppSettings.FromJson("{\"Layout\":1}").HighReportRate)
            throw new Exception("High rate is enabled by default or opted in during migration");

        Navigate(window, "overview");
        var row = Field<MainWindow.HighRateView>(window, "highRateView");
        var original = controller.Info;
        bool previous = settings.HighReportRate;
        var infoField = typeof(ControllerService).GetField("info", Private)!;
        void Show(ConnectionInfo info) {
            infoField.SetValue(controller, info);
            window.GetType().GetMethod("UpdateStatus", Private)!.Invoke(window, [info]);
        }
        var idle = new ConnectionInfo(ConnectionPhase.Idle, "");
        var connected = new ConnectionInfo(ConnectionPhase.Connected, "已连接", Hertz: 66.7, Reports: 145);
        try {
            settings.HighReportRate = false;
            Show(idle);
            window.Content.UpdateLayout();
            if (row.Toggle.IsOn || row.Toggle.IsEnabled != ControllerService.HighRateSupported ||
                AutomationProperties.GetName(row.Toggle) != "高回报率（实验）" ||
                !AutomationProperties.GetHelpText(row.Toggle).Contains(row.Status.Text))
                throw new Exception("High rate is missing its platform guard or accessible description");
            if (ControllerService.HighRateSupported) {
                if (!row.Status.Text.Contains("自动回退") || !row.Toggle.IsTabStop || !row.Toggle.Focus(FocusState.Keyboard))
                    throw new Exception("High rate lacks fallback guidance or keyboard access");
                // The service can enter preparation before the dispatched UI refresh.
                infoField.SetValue(controller, new ConnectionInfo(ConnectionPhase.Preparing, ""));
                row.Toggle.IsOn = true;
                if (row.Toggle.IsOn || settings.HighReportRate) throw new Exception("A stale click changed an active connection");
                Show(idle);
                row.Toggle.IsOn = true;
                if (!settings.HighReportRate || !AppSettings.Load().HighReportRate)
                    throw new Exception("High rate was not persisted for the next connection");
                foreach (var phase in Enum.GetValues<ConnectionPhase>()) {
                    var info = new ConnectionInfo(phase, "");
                    Show(info);
                    if (row.Toggle.IsEnabled != info.CanStart || !row.Toggle.IsOn)
                        throw new Exception("High rate is editable or out of sync during " + phase);
                }
                Show(connected);
                row.Toggle.IsOn = false;
                if (!row.Toggle.IsOn || !settings.HighReportRate) throw new Exception("A connected toggle accepted a change");
            }

            // Exercise both capability branches independently of the Windows version running this test.
            settings.HighReportRate = true;
            Show(idle);
            var unavailable = new MainWindow.HighRateView(window, false);
            if (unavailable.Toggle.IsEnabled || unavailable.Toggle.IsOn || !unavailable.Status.Text.Contains("不支持") ||
                !settings.HighReportRate) throw new Exception("Unavailable platform exposes high rate or erases the saved preference");
            var supported = ControllerService.HighRateSupported ? row : new MainWindow.HighRateView(window, true);
            const string fallback = "已回退到常规回报率，蓝牙适配器未接受更短的连接间隔。";
            foreach (var status in new[] { "正在尝试提速", "高回报率已生效", fallback }) {
                supported.Refresh(connected, status);
                if (!supported.Status.Text.Contains(status) || !supported.Toggle.IsOn || supported.Toggle.IsEnabled)
                    throw new Exception("High-rate session state lost the preference or status: " + status);
            }
            row.View.Width = 310;
            window.Content.UpdateLayout();
            await Task.Delay(80);
            window.Content.UpdateLayout();
            double textRight = row.Status.TransformToVisual(row.View).TransformPoint(default).X + row.Status.ActualWidth;
            double switchLeft = row.Toggle.TransformToVisual(row.View).TransformPoint(default).X;
            if (row.Status.ActualWidth <= 0 || textRight > switchLeft + 1 || switchLeft + row.Toggle.ActualWidth > 311)
                throw new Exception("Narrow high-rate status overlaps its toggle or clips");
            supported.Refresh(idle, fallback);
            if (supported.Status.Text.Contains(fallback) || !supported.Toggle.IsEnabled)
                throw new Exception("Idle overview retained a stale high-rate session status");
            if (ControllerService.HighRateSupported) {
                row.Toggle.IsOn = false;
                if (settings.HighReportRate || AppSettings.Load().HighReportRate)
                    throw new Exception("Disconnect did not restore the ability to turn off high rate");
            }
            Passed.Add("High rate is opt-in, accessible, platform guarded, locked in use and preserves preferences on fallback");
        } finally {
            row.View.Width = double.NaN;
            settings.HighReportRate = previous;
            settings.Save();
            Show(original);
        }
    }
}
