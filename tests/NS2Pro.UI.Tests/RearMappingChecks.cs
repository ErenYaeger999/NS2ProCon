using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using NS2Pro.App;
using NS2Pro.App.Services;
using NS2Pro.Core;
using Windows.Foundation;

internal static partial class Program
{
    private static async Task CheckRearMappingAsync(MainWindow window, AppSettings settings,
        Action<ConnectionInfo, ControllerInput?> setInput, int width)
    {
        if (!AppSettings.IsPreview) throw new Exception("Rear mapping checks require preview settings");
        var root = (FrameworkElement)window.Content;
        var scroll = Field<ScrollViewer>(window, "pageScroll");
        Navigate(window, "mapping");
        root.UpdateLayout();
        var page = Field<StackPanel>(window, "page");
        T Find<T>(string name) where T : FrameworkElement => Descendants(page).OfType<T>().Single(x => x.Name == name);
        var gl = Find<ComboBox>("RearGL");
        var gr = Find<ComboBox>("RearGR");
        var recordGL = Find<ButtonBase>("RecordGL");
        var recordGR = Find<ButtonBase>("RecordGR");
        var reset = Find<ButtonBase>("ResetRearButtons");
        var previewGL = Find<TextBlock>("PreviewGL");
        var previewGR = Find<TextBlock>("PreviewGR");
        var options = Field<Dictionary<ButtonLayout, RadioButton>>(Field<object>(window, "live"), "layoutOptions");
        static void Choose(ComboBox box, RearButtonTarget target) =>
            box.SelectedItem = box.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, target));
        void CheckPair(RearButtonMapping expected)
        {
            var saved = AppSettings.Load();
            if (saved.LoadWarning is not null || settings.RearButtons != expected || saved.RearButtons != expected ||
                !Equals((gl.SelectedItem as ComboBoxItem)?.Tag, expected.GL) ||
                !Equals((gr.SelectedItem as ComboBoxItem)?.Tag, expected.GR))
                throw new Exception($"Rear selectors, live and saved mappings disagree at {width}, expected {expected}");
        }

        // A previous interrupted preview run may have left a binding in the isolated file.
        if (settings.RearButtons != default) await InvokeAsync(reset);
        if (new AppSettings().RearButtons != default || recordGL.IsEnabled || recordGR.IsEnabled)
            throw new Exception("Rear mappings must start unbound and recording must need a connection");
        foreach (var box in new[] { gl, gr }) {
            var targets = box.Items.Cast<ComboBoxItem>().Select(item => (RearButtonTarget)item.Tag);
            if (!box.IsEnabled || box.SelectedIndex != 0 || !targets.Order().SequenceEqual(Enum.GetValues<RearButtonTarget>()))
                throw new Exception(box.Name + " lacks an independent, complete offline target list");
        }
        CheckPair(default);
        Choose(gl, RearButtonTarget.A);
        CheckPair(new(RearButtonTarget.A, RearButtonTarget.None));
        Choose(gr, RearButtonTarget.A);
        CheckPair(new(RearButtonTarget.A, RearButtonTarget.A));
        Choose(gr, RearButtonTarget.ZL);
        var pair = new RearButtonMapping(RearButtonTarget.A, RearButtonTarget.ZL);
        CheckPair(pair);

        var center = new StickCalibration(new(2048, 2048), new(2047, 2047), new(2048, 2048));
        ControllerInput Native(byte extra) => ControllerProtocol.Decode(
            [0, 0x20, 0, 0, extra, 0, 8, 128, 0, 8, 128], center, center, settings.Layout, settings.Deadzone, settings.RearButtons);
        settings.PlayStationLayout = ButtonLayout.Labels;
        var enhanced = new ConnectionInfo(ConnectionPhase.Connected, "已连接") { Output = GameOutputMode.DualSenseExperimental };
        setInput(enhanced, Native(0));
        if (!recordGL.IsEnabled || !recordGR.IsEnabled || !previewGL.Text.Contains('A') || !previewGL.Text.Contains('×'))
            throw new Exception($"Connected rear recording or A preview missing at {width}: {previewGL.Text}");
        options[ButtonLayout.Positions].IsChecked = true;
        CheckPair(pair);
        if (previewGL.Text.Contains('B') || !previewGL.Text.Contains('○') || !previewGR.Text.Contains("L2"))
            throw new Exception($"Rear previews ignore layout or actual output: {previewGL.Text}, {previewGR.Text}");
        await InspectRearCardAsync(root, scroll, width, gl, gr, recordGL, recordGR, reset, previewGL, previewGR);
        if (width == 1200) {
            // Exercise the real record buttons, dispatch continuation, save and cancellation
            // together, with only a synthetic input session and in-memory output.
            var service = Field<ControllerService>(window, "controller");
            var field = service.GetType().GetField("inputPump", Private)!;
            if (field.GetValue(service) is not null) throw new Exception("Expected isolated preview service");
            using var session = new InputStreamSession();
            using var pad = new ProbePad();
            await using var pump = new ControllerInputPump(session, pad, null, null, new(), settings,
                [center, center], (_, _, _) => { }, () => { });
            void Send(byte right = 0) => pump.ReceiveNative([0, 0x20, right, 0, 0, 0, 8, 128, 0, 8, 128],
                System.Diagnostics.Stopwatch.GetTimestamp());
            field.SetValue(service, pump);
            try {
                Send();
                await InvokeAsync(recordGL);
                if (gl.IsEnabled || recordGR.IsEnabled || !Equals(recordGL.Content, "取消录入"))
                    throw new Exception("Recording must lock other controls while leaving cancel accessible");
                int updates = pad.Updates;
                Send(); Send(1); // Physical B, logical A under the position preset.
                if (pad.Updates != updates || settings.RearButtons != pair)
                    throw new Exception("Recording leaked a press or bound it before release");
                Send();
                for (int i = 0; i < 50 && !gl.IsEnabled; i++) await Task.Delay(20);
                CheckPair(pair with { GL = RearButtonTarget.B });
                await InvokeAsync(recordGR);
                Send(); Send(8);
                await InvokeAsync(recordGR);
                Send();
                CheckPair(pair with { GL = RearButtonTarget.B });
                if (!gl.IsEnabled || !gr.IsEnabled) throw new Exception("Cancel left selectors disabled");
                Choose(gl, RearButtonTarget.A);
                await InvokeAsync(recordGL);
                Send(); Send(8);
                Navigate(window, "test");
                Send();
                Navigate(window, "mapping");
                await Task.Delay(50);
                if (!gl.IsEnabled || !recordGR.IsEnabled) throw new Exception("Navigating away left recording active");
                CheckPair(pair);
                Passed.Add("Recording from the mapping page waits for release, saves physical buttons and cancels without forwarding");
            } finally { field.SetValue(service, null); }
        }

        window.GetType().GetMethod("OpenTest", Private)!.Invoke(window, [Type.Missing]);
        root.UpdateLayout();
        var readout = Field<object>(window, "testReadout");
        var compact = (TextBlock)readout.GetType().GetProperty("CompactKeys")!.GetValue(readout)!;
        var physicalZL = (ProgressBar)window.GetType().GetProperty("leftTrigger", Private)!.GetValue(window)!;
        void CheckInput(ConnectionInfo connection, ControllerInput input, string physical, string output)
        {
            setInput(connection, input);
            string Reading(string name) => Field<TextBlock>(readout, name).Text;
            if (Reading("physical") != physical || Reading("output") != output ||
                compact.Visibility == Visibility.Visible && (!compact.Text.Contains(physical) ||
                    !compact.Text.Contains(output)))
                throw new Exception($"Rear readout {width} expected {physical} / {output}, got {compact.Text}");
            if (physicalZL.Value != 0) throw new Exception("GR bound to ZL also lights the physical trigger");
        }
        var xbox = enhanced with { Output = GameOutputMode.Xbox };
        if (settings.Layout != ButtonLayout.Labels || settings.PlayStationLayout != ButtonLayout.Positions)
            throw new Exception("PlayStation layout leaked to Xbox");
        settings.Layout = ButtonLayout.Positions;
        CheckInput(xbox, Native(8), "GL", "B");
        CheckInput(xbox, Native(4), "GR", "LT");
        CheckInput(xbox, Native(12), "GL + GR", "B + LT");
        var common = new byte[63];
        common[7] = 3; // FD2 bits 24 and 25 are GR and GL.
        new byte[] { 0, 8, 128, 0, 8, 128 }.CopyTo(common, 10);
        CheckInput(enhanced, ControllerProtocol.DecodeCommon(common, center, center, settings.Layout,
            settings.Deadzone, 0x20, settings.RearButtons), "GL + GR", "○ + L2");
        Navigate(window, "mapping");
        root.UpdateLayout();
        CheckPair(pair);
        setInput(new(ConnectionPhase.WaitingForInput, "等待输入"), null);
        if (recordGL.IsEnabled || recordGR.IsEnabled) throw new Exception("Recording remains enabled after input loss");
        await InvokeAsync(reset);
        CheckPair(default);
        if (gl.SelectedIndex != 0 || gr.SelectedIndex != 0 || settings.Layout != ButtonLayout.Positions ||
            reset.IsEnabled || previewGL.Text != "仅检测" || previewGR.Text != "仅检测")
            throw new Exception("Clearing rear buttons leaves a stale selection or preview, or changes the ABXY preset");
        options[ButtonLayout.Labels].IsChecked = true;
        setInput(new(ConnectionPhase.Idle, ""), null);
        scroll.ChangeView(null, 0, null, true);
        Passed.Add($"Rear mapping {width}: independent and shared targets, persistence, reset, recording availability and Xbox / DualSense readouts");
    }

    private static async Task InvokeAsync(ButtonBase button)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
        if (!button.IsEnabled || peer?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
            throw new Exception("Cannot invoke " + button.Name);
        var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClick(object sender, RoutedEventArgs args) => clicked.TrySetResult();
        button.Click += OnClick;
        try {
            invoke.Invoke();
            await clicked.Task.WaitAsync(TimeSpan.FromSeconds(2));
        } finally { button.Click -= OnClick; }
    }

    private static async Task InspectRearCardAsync(FrameworkElement root, ScrollViewer scroll, int width,
        params FrameworkElement[] items)
    {
        // BuildPage queues its return to the top at low priority. Wait behind it
        // before moving to the rear controls, even on a busy desktop.
        var navigated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => navigated.TrySetResult()))
            throw new Exception("Window closed before navigation settled");
        await navigated.Task.WaitAsync(TimeSpan.FromSeconds(3));
        root.UpdateLayout();
        Rect Bounds(FrameworkElement item) => item.TransformToVisual(scroll).TransformBounds(new(0, 0, item.ActualWidth, item.ActualHeight));
        double top = items.Min(item => Bounds(item).Top), bottom = items.Max(item => Bounds(item).Bottom);
        var target = Math.Clamp(scroll.VerticalOffset + (top + bottom - scroll.ViewportHeight) / 2, 0, scroll.ScrollableHeight);
        scroll.ChangeView(null, target, null, true);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        do {
            await Task.Delay(16);
            root.UpdateLayout();
            if (elapsed.Elapsed > TimeSpan.FromSeconds(3))
                throw new Exception($"Rear mapping scroll at {width} stopped at {scroll.VerticalOffset}, expected {target}");
        } while (Math.Abs(scroll.VerticalOffset - target) > 1);
        for (int i = 0; i < items.Length; i++) {
            var item = items[i];
            var rect = Bounds(item);
            if (item.Visibility != Visibility.Visible || rect.Width <= 0 || rect.Height <= 0 ||
                rect.Top < -1 || rect.Bottom > scroll.ViewportHeight + 1 || rect.Left < scroll.Padding.Left - 1 ||
                rect.Right > scroll.ActualWidth - scroll.Padding.Right + 1)
                throw new Exception($"{item.Name} clipped at {width}: {rect} in {scroll.ActualWidth} x {scroll.ViewportHeight}");
            for (int j = 0; j < i; j++) {
                var other = Bounds(items[j]);
                if (Math.Min(rect.Right, other.Right) > Math.Max(rect.Left, other.Left) + 1 &&
                    Math.Min(rect.Bottom, other.Bottom) > Math.Max(rect.Top, other.Top) + 1)
                    throw new Exception($"{item.Name} overlaps {items[j].Name} at {width}");
            }
        }
        if (width is 600 or 1200 && Environment.GetCommandLineArgs().Contains("--capture-layout"))
            await Capture(root, $"rear-{width}.png");
        foreach (var item in items.OfType<Control>())
            if (!item.IsTabStop || !item.Focus(FocusState.Keyboard))
                throw new Exception($"{item.Name} rejects keyboard focus at {width}");
    }
}
