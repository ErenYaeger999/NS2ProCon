using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NS2Pro.App.Services;
using NS2Pro.Core;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private enum TestSection { Input, Rumble, Motion }
    private TestSection activeTest;
    private readonly Dictionary<TestSection, (RadioButton Tab, FrameworkElement Panel)> testSections = new();
    private TestReadout? testReadout;

    private void BuildTestPage()
    {
        title.Text = "手柄测试"; subtitle.Text = "";
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        var segments = new Border { Background = Brush("FFFFFF"), BorderBrush = Brush(AppPalette.Border),
            BorderThickness = new(1), CornerRadius = new(12), Padding = new(4), Child = tabs,
            HorizontalAlignment = HorizontalAlignment.Left };
        var action = connectButton;
        var toolbar = ConnectionRow(segments, action);
        action.VerticalAlignment = VerticalAlignment.Center;
        toolbar.SizeChanged += (_, args) => {
            bool stack = args.NewSize.Width < 384;
            if (stack == (toolbar.RowDefinitions.Count > 0)) return;
            toolbar.RowDefinitions.Clear();
            if (stack) {
                toolbar.RowDefinitions.Add(new() { Height = GridLength.Auto });
                toolbar.RowDefinitions.Add(new() { Height = GridLength.Auto });
            }
            toolbar.RowSpacing = stack ? 8 : 0;
            Grid.SetColumnSpan(segments, stack ? 2 : 1);
            Grid.SetRow(action, stack ? 1 : 0);
            Grid.SetColumn(action, stack ? 0 : 1);
        };
        page.Children.Add(toolbar);
        page.Children.Add(statusText);
        var panels = new Grid();
        page.Children.Add(panels);
        testSections.Clear();
        void AddSection(TestSection section, string label, FrameworkElement panel)
        {
            var tab = new RadioButton { Content = label, GroupName = "ControllerTest",
                Style = (Style)Application.Current.Resources["LayoutPresetOptionStyle"],
                Padding = new(15, 7, 15, 7), IsChecked = section == TestSection.Input };
            testSections.Add(section, (tab, panel));
            panel.Visibility = tab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            tabs.Children.Add(tab); panels.Children.Add(panel);
            tab.Checked += (_, _) => {
                activeTest = section;
                foreach (var (key, item) in testSections)
                    item.Panel.Visibility = key == section ? Visibility.Visible : Visibility.Collapsed;
                pageScroll.ChangeView(null, 0, null, true);
                if (selectedPage == "test") UpdateLiveInput();
            };
        }
        activeTest = TestSection.Input;
        AddSection(TestSection.Input, "按键与摇杆", BuildInputPanel());
        AddSection(TestSection.Rumble, "震动", (FrameworkElement)RumbleTestCard());
        AddSection(TestSection.Motion, "六轴", (FrameworkElement)MotionTestCard());
    }

    private void OpenTest(TestSection section = TestSection.Input)
    {
        SelectPage("test");
        if (testSections.TryGetValue(section, out var view)) view.Tab.IsChecked = true;
        pageScroll.ChangeView(null, 0, null, true);
    }

    private void UpdateTestStatus(ConnectionPresentation state)
    {
        var info = state.Info;
        var style = (Style)Application.Current.Resources[info.IsActive ? "DefaultButtonStyle" : "AccentButtonStyle"];
        if (connectButton.Style != style) connectButton.Style = style;
        statusText.Text = info.Phase switch {
            ConnectionPhase.Idle when state.RequiresSetup => "连接前请先检查 Nintendo 输出组件。",
            ConnectionPhase.Idle when settings.Grip == ControllerGrip.JoyPair => "点击「连接手柄」，再长按两只手柄侧边的 SYNC 键。",
            ConnectionPhase.Idle => "先拔掉 USB 线，点击「连接手柄」，再长按顶部 SYNC 键。",
            ConnectionPhase.Connected when state.Fallback => ConnectionPresentation.FallbackMessage,
            ConnectionPhase.Connected => "",
            _ => info.Message
        };
        statusText.Visibility = statusText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        testReadout?.ShowConnection(state, settings.LayoutFor(state.Mode), settings.Grip);
    }

    private FrameworkElement BuildInputPanel()
    {
        var content = new StackPanel { Spacing = 14 };
        var model = controllerView;
        testReadout = new TestReadout(() => SelectPage("mapping"));
        var readings = testReadout;
        var name = live.modelTitle = Text(settings.Grip.Name(), 18, true);
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
            Children = { new Border { Width = 8, Height = 8, CornerRadius = new(4), Background = Brush(AppPalette.Accent) },
                Text("按下时高亮", 12, false, AppPalette.Muted) } };
        var header = ConnectionRow(name, new Grid { Children = { legend, readings.CompactStats } });
        var artwork = new StackPanel { Spacing = 14, Children = { header, model, readings.CompactKeys },
            VerticalAlignment = VerticalAlignment.Center };
        var preview = Card(artwork, 20);
        var hero = new Grid { ColumnSpacing = 16 };
        hero.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        var sidebar = new ColumnDefinition { Width = new(315) };
        hero.ColumnDefinitions.Add(sidebar);
        hero.Children.Add(preview);
        Grid.SetColumn(readings.Panel, 1); hero.Children.Add(readings.Panel);
        void FitPreview()
        {
            var width = hero.ActualWidth;
            if (width < 1) return;
            bool compact = width < 700;
            var side = compact ? 0 : Math.Clamp(width * .35, 276, 368);
            sidebar.Width = new(side);
            hero.ColumnSpacing = compact ? 0 : 16;
            readings.Compact = compact;
            legend.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            name.FontSize = compact ? 15 : 18;
            preview.Padding = new(compact ? 12 : 20);
            artwork.Spacing = compact ? 10 : 14;
            // Preserve the vector's uniform scale and leave space for the trigger and rear indicators.
            double naturalHeight = compact ? width * .68 : (width - side - 56) * .84;
            double available = Math.Max(286, pageScroll.ActualHeight - 154);
            model.Height = Math.Clamp(Math.Min(naturalHeight, available), compact ? 286 : 320, compact ? 380 : 510);
        }
        hero.SizeChanged += (_, _) => FitPreview();
        pageScroll.SizeChanged += (_, _) => FitPreview();
        content.Children.Add(hero);
        var left = leftPlot; var right = rightPlot;
        var trail = new CheckBox { Content = "显示摇杆轨迹", IsChecked = left.ShowTrail };
        trail.Checked += (_, _) => left.ShowTrail = right.ShowTrail = true;
        trail.Unchecked += (_, _) => left.ShowTrail = right.ShowTrail = false;
        var clear = new Button { Content = "清空轨迹" };
        clear.Click += (_, _) => { left.Clear(); right.Clear(); };
        var axes = new StackPanel { Spacing = 4, Children = { Text("摇杆与扳机", 18, true),
            Text("● 原始输入    ○ 死区处理后", 12, false, AppPalette.Muted) } };
        var axisHeader = ConnectionRow(axes, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center, Children = { trail, clear } });
        axisHeader.Margin = new(2, 8, 2, 0);
        content.Children.Add(axisHeader);
        content.Children.Add(Columns(StickCard("左摇杆", leftPlot, leftValues, leftOutput, leftOffset), StickCard("右摇杆", rightPlot, rightValues, rightOutput, rightOffset), 1, 1));
        content.Children.Add(Columns(TriggerCard("ZL · 左扳机", leftTrigger, live.leftTriggerState), TriggerCard("ZR · 右扳机", rightTrigger, live.rightTriggerState), 1, 1));
        content.Children.Add(Text("松开摇杆后观察中心偏移。数字扳机只有按下和松开两种状态。", 12, false, AppPalette.Muted));
        var top = new HyperlinkButton { Content = "回到顶部" };
        top.Click += (_, _) => { pageScroll.ChangeView(null, 0, null, true); testSections[TestSection.Input].Tab.Focus(FocusState.Programmatic); };
        content.Children.Add(top);
        return content;
    }

    private void UpdateTestInput(ControllerInput? state)
    {
        if (activeTest == TestSection.Rumble) { UpdateRumbleStatus(); return; }
        if (activeTest == TestSection.Motion) { UpdateMotionTest(); return; }
        controllerView.Update(state);
        testReadout?.ShowInput(state, controller.RecentPress, settings.Screenshots.AppliesTo(CurrentOutputMode));
        leftPlot.Update(state?.UnfilteredLeft, state?.Left, settings.Deadzone); rightPlot.Update(state?.UnfilteredRight, state?.Right, settings.Deadzone);
        bool zl = ControllerProtocol.IsPressed("ZL", state), zr = ControllerProtocol.IsPressed("ZR", state);
        live.leftTriggerState.Text = state is null ? "等待输入" : zl ? "已按下" : "未按下";
        live.rightTriggerState.Text = state is null ? "等待输入" : zr ? "已按下" : "未按下";
        leftTrigger.Value = zl ? 255 : 0; rightTrigger.Value = zr ? 255 : 0;
        if (state is null) {
            leftValues.Text = rightValues.Text = "X  —    Y  —";
            leftOutput.Text = rightOutput.Text = "输出  — / —";
            leftOffset.Text = rightOffset.Text = "中心偏移  —";
            return;
        }
        var left = state.UnfilteredLeft; var right = state.UnfilteredRight;
        var leftFiltered = state.Left; var rightFiltered = state.Right;
        leftValues.Text = $"X  {left.X:+0.000;-0.000;+0.000}    Y  {left.Y:+0.000;-0.000;+0.000}";
        rightValues.Text = $"X  {right.X:+0.000;-0.000;+0.000}    Y  {right.Y:+0.000;-0.000;+0.000}";
        leftOutput.Text = $"输出  {leftFiltered.X:F3} / {leftFiltered.Y:F3}"; rightOutput.Text = $"输出  {rightFiltered.X:F3} / {rightFiltered.Y:F3}";
        leftOffset.Text = $"中心偏移  {Math.Sqrt(left.X * left.X + left.Y * left.Y) * 100:F1}%";
        rightOffset.Text = $"中心偏移  {Math.Sqrt(right.X * right.X + right.Y * right.Y) * 100:F1}%";
    }

    // Keep both arrangements in their own visual trees. A resize never moves a focused element.
    private sealed class TestReadout
    {
        public Grid Panel { get; } = new() { RowSpacing = 14 };
        public TextBlock CompactStats { get; } = Text("", 12, false, AppPalette.Muted);
        public TextBlock CompactKeys { get; } = Text("", 13, true);
        private readonly TextBlock rateTitle = Text("回报率", 12, false, AppPalette.Muted);
        private readonly TextBlock rate = Text("—", 23, true);
        private readonly TextBlock reports = Text("—", 23, true);
        private readonly TextBlock source = Text("等待连接", 12, false, AppPalette.Muted);
        private readonly TextBlock physical = Text("—", 16, true);
        private readonly TextBlock output = Text("—", 16, true);
        private readonly TextBlock outputName = Text("", 13, false, AppPalette.Muted);
        private readonly TextBlock footnote = Text("", 12, false, AppPalette.Muted);
        private readonly HyperlinkButton layout = new() { Padding = new(2, 0, 2, 0), FontSize = 13 };
        private readonly Border physicalKey;
        private readonly SolidColorBrush selected = Brush(AppPalette.Soft), normal = Brush("F4F5F6");
        private readonly SolidColorBrush red = Brush(AppPalette.AccentText), ink = Brush(AppPalette.Text);
        private GameOutputMode mode;
        private (int Physical, ushort Buttons, byte Left, byte Right, int Recent, bool Available, GameOutputMode Mode, uint Native, bool LocalShot, TouchpadAction Touchpad)? last;

        public bool Compact
        {
            set {
                Panel.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
                CompactKeys.Visibility = CompactStats.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        public TestReadout(Action openMapping)
        {
            Panel.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Panel.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
            var metrics = new Grid { ColumnSpacing = 15 };
            metrics.ColumnDefinitions.Add(new()); metrics.ColumnDefinitions.Add(new());
            metrics.Children.Add(new StackPanel { Spacing = 3, Children = { rateTitle, rate } });
            var counts = new StackPanel { Spacing = 3, Children = { Text("本次接收", 12, false, AppPalette.Muted), reports } };
            const string reportHint = "本次连接收到的输入报告总数。只累计次数，原始报告不会写入硬盘。";
            ToolTipService.SetToolTip(counts, reportHint);
            ToolTipService.SetToolTip(CompactStats, reportHint);
            Grid.SetColumn(counts, 1); metrics.Children.Add(counts);
            source.VerticalAlignment = VerticalAlignment.Center;
            Panel.Children.Add(Card(new StackPanel { Spacing = 18, Children = {
                ConnectionRow(Text("实时输入", 17, true), source), metrics } }, 20));

            layout.Click += (_, _) => openMapping();
            ToolTipService.SetToolTip(layout, "查看按键映射");
            var values = new Grid { RowSpacing = 12 };
            void AddRow(FrameworkElement row, bool expand = false) {
                Grid.SetRow(row, values.RowDefinitions.Count);
                values.RowDefinitions.Add(new() { Height = expand ? new(1, GridUnitType.Star) : GridLength.Auto });
                values.Children.Add(row);
            }
            Border Key(TextBlock value) {
                value.HorizontalAlignment = HorizontalAlignment.Center;
                value.VerticalAlignment = VerticalAlignment.Center;
                return new Border { CornerRadius = new(9), Padding = new(12, 6, 12, 6), MinWidth = 46,
                    MinHeight = 36, Background = normal, Child = value, MaxWidth = 158, VerticalAlignment = VerticalAlignment.Center };
            }
            Grid Line(TextBlock label, Border key) {
                label.VerticalAlignment = VerticalAlignment.Center;
                return ConnectionRow(label, key);
            }
            physicalKey = Key(physical);
            var heading = Text("按键映射", 17, true); heading.VerticalAlignment = VerticalAlignment.Center;
            AddRow(ConnectionRow(heading, layout));
            AddRow(Line(Text("手柄按键", 13, false, AppPalette.Muted), physicalKey), true);
            AddRow(Line(outputName, Key(output)), true);
            AddRow(new Border { Height = 1, Background = Brush(AppPalette.Border) });
            footnote.MinHeight = 36;
            AddRow(footnote);
            var mapping = Card(values, 20);
            Grid.SetRow(mapping, 1); Panel.Children.Add(mapping);
            Compact = false;
        }

        public void ShowConnection(ConnectionPresentation view, ButtonLayout preset, ControllerGrip grip)
        {
            bool pair = grip == ControllerGrip.JoyPair;
            rateTitle.Text = pair ? "合计回报率" : "回报率";
            var info = view.Info;
            mode = view.Mode;
            source.Text = view.Connected ? "正在接收" : view.PhaseLabel;
            string hz = view.Connected ? $"{info.Hertz:F1} Hz" : "—";
            rate.Text = hz;
            reports.Text = view.Connected ? $"{info.Reports:N0}" : "—";
            CompactStats.Text = view.Connected ? $"{(pair ? "合计 " : "")}{hz}  ·  {info.Reports:N0} 份报告" : "等待输入";
            outputName.Text = mode switch {
                GameOutputMode.Switch2Pro => "Switch 2 Pro",
                GameOutputMode.DualSenseExperimental => "DualSense",
                _ => "Xbox 360"
            };
            layout.Content = mode.LayoutName(preset) + " 布局  ›";
        }

        public void ShowInput(ControllerInput? input, ControllerInput? recent, bool localShot = false)
        {
            static int Id(ControllerInput? item) => item is null ? 0 :
                item.RightButtons | item.LeftButtons << 8 | item.ExtraButtons << 16;
            if (input is null) recent = null;
            bool down = Id(input) != 0;
            var shown = down ? input : recent;
            var report = shown?.Xbox ?? default;
            var touchpad = mode == GameOutputMode.DualSenseExperimental ? shown?.Touchpad ?? TouchpadAction.None : TouchpadAction.None;
            var key = (Id(input), report.Buttons, report.LeftTrigger, report.RightTrigger, Id(recent), input != null, mode, shown?.NintendoButtons ?? 0u, localShot, touchpad);
            if (last == key) return;
            last = key;
            physicalKey.Background = down ? selected : normal;
            physical.Foreground = down ? red : ink;
            physical.Text = shown is null ? "—" : PhysicalLabels(shown);
            output.Text = shown is null ? "—" : mode == GameOutputMode.Switch2Pro ?
                NintendoLabels(shown) : XboxLabels(report, mode == GameOutputMode.DualSenseExperimental, touchpad);
            bool noOutput = shown is not null && output.Text == "未映射";
            bool shot = ControllerProtocol.IsPressed("截图", shown);
            bool hasRear = ControllerProtocol.IsPressed("GL", shown) || ControllerProtocol.IsPressed("GR", shown);
            footnote.Text = input is null ? "连接手柄后，可查看按键在游戏中的对应关系。" :
                shot && localShot ? "截图键由连接器处理，可在设置中更改保存位置。" :
                shot && noOutput ? "可在「设置与诊断」中开启手柄截图。" :
                recent is not null && Id(recent) != Id(input) ? "最近按下  " + PhysicalLabels(recent) + "  ·  保留 1 秒" :
                noOutput && hasRear ? "当前没有游戏按键输出，可在「按键映射」中设置背键。" :
                noOutput ? "此按键仅用于检测，未映射到游戏。" : down ? "松开后保留最近记录 1 秒。" :
                "按下任意按键，在这里查看映射结果。";
            CompactKeys.Text = shown is null ? footnote.Text :
                (down ? "手柄 " : "最近按下 ") + physical.Text +
                "    →    " + outputName.Text + "  " + output.Text +
                (down && recent is not null && Id(recent) != Id(input) ? "\n最近按下  " + PhysicalLabels(recent) : "");
        }
    }
    private static readonly string[] Keys = ["A","B","X","Y","L","R","ZL","ZR","−","+","LS","RS","↑","↓","←","→","HOME","截图","GL","GR","C"];
    private static string PhysicalLabels(ControllerInput input) => string.Join(" + ", Keys.Where(key => ControllerProtocol.IsPressed(key, input)));
    private static string NintendoLabels(ControllerInput input)
    {
        uint buttons = input.NintendoButtons;
        return buttons == 0 ? "未映射" : PhysicalLabels(input with {
            RightButtons = (byte)buttons, LeftButtons = (byte)(buttons >> 8), ExtraButtons = (byte)(buttons >> 16)
        });
    }
    private static string XboxLabels(XboxReport input, bool dualSense = false, TouchpadAction touchpad = TouchpadAction.None)
    {
        var pressed = new List<string>();
        foreach (var (mask, label) in new (ushort, string)[] { (0x1000,"A"),(0x2000,"B"),(0x4000,"X"),(0x8000,"Y"),(0x100,"LB"),(0x200,"RB"),(0x10,"Start"),(0x20,"Back"),(0x40,"LS"),(0x80,"RS"),(1,"↑"),(2,"↓"),(4,"←"),(8,"→") })
            if ((input.Buttons & mask) != 0) pressed.Add(label);
        if (input.LeftTrigger > 0) pressed.Add("LT"); if (input.RightTrigger > 0) pressed.Add("RT");
        if (dualSense) for (int i = 0; i < pressed.Count; i++) pressed[i] = pressed[i] switch {
            "A" => "×", "B" => "○", "X" => "□", "Y" => "△", "LB" => "L1", "RB" => "R1",
            "LT" => "L2", "RT" => "R2", "LS" => "L3", "RS" => "R3", "Start" => "Options", "Back" => "Create", _ => pressed[i]
        };
        if (dualSense && touchpad != TouchpadAction.None)
            pressed.Add((touchpad == TouchpadAction.Click ? "" : "触摸板") + TouchpadLabel(touchpad));
        return pressed.Count == 0 ? "未映射" : string.Join(" + ", pressed);
    }
}
