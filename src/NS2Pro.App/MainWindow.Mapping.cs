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
    private void BuildMappingPage()
    {
        title.Text = "按键映射"; subtitle.Text = "布局只调整按键对应关系。游戏中的提示图标由游戏决定。";
        var heading = Text("", 17, true);
        var chooseDevice = new HyperlinkButton { Content = "选择游戏输出", Padding = new(0) };
        chooseDevice.Click += (_, _) => OpenOutputSettings();
        page.Children.Add(ConnectionRow(heading, chooseDevice));
        var presets = Columns(LayoutCard(ButtonLayout.Labels), LayoutCard(ButtonLayout.Positions), 1, 1);
        var detail = new StackPanel { Spacing = 14 };
        var otherButtons = new Expander { Header = "其他按键对照", Content = detail,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var nativeLayout = Card(ConnectionRow(new StackPanel { Spacing = 7, VerticalAlignment = VerticalAlignment.Center, Children = {
            Text("按键与手柄标识一致", 16, true),
            Text("保留 HOME 和 C 键。可用功能取决于游戏或模拟器对二代 Pro 的支持。", 13, false, AppPalette.Muted)
        } }, ButtonDiamond(GameOutputMode.Switch2Pro, ButtonLayout.Labels)), 18);
        var touchpad = TouchpadMapping();
        var controls = live;
        controls.renderLayout = mode => {
            bool ps = mode == GameOutputMode.DualSenseExperimental;
            bool native = mode == GameOutputMode.Switch2Pro;
            heading.Text = mode.Name() + (native ? " · 原生布局" : " · 按键布局");
            presets.Visibility = native ? Visibility.Collapsed : Visibility.Visible;
            touchpad.Visibility = ps ? Visibility.Visible : Visibility.Collapsed;
            nativeLayout.Visibility = native ? Visibility.Visible : Visibility.Collapsed;
            otherButtons.Visibility = native ? Visibility.Collapsed : Visibility.Visible;
            detail.Children.Clear();
            if (native) return;
            foreach (var (layout, card) in controls.layoutCards) {
                var choice = controls.layoutOptions[layout];
                choice.Content = mode.LayoutName(layout);
                string target = FaceTarget(mode, layout);
                string tip = $"手柄 A  →  游戏 {target}";
                AutomationProperties.SetName(choice, choice.Content + " 布局，" + tip);
                card.Example.Text = tip;
                card.Output.Child = ButtonDiamond(mode, layout);
            }
            detail.Children.Add(Columns(MappingTile("肩键", Keycaps(false, false, "L", "R"), Keycaps(true, false, ps ? "L1" : "LB", ps ? "R1" : "RB")),
                MappingTile("扳机", Keycaps(false, false, "ZL", "ZR"), Keycaps(true, false, ps ? "L2" : "LT", ps ? "R2" : "RT")), 1, 1));
            detail.Children.Add(Columns(MappingTile("菜单", Keycaps(false, false, "+", "−"), Keycaps(true, false, ps ? "Options" : "Start", ps ? "Create" : "Back")),
                MappingTile("摇杆按下", Keycaps(false, true, "L↓", "R↓"), Keycaps(true, true, ps ? "L3" : "LS", ps ? "R3" : "RS")), 1, 1));
            detail.Children.Add(Columns(MappingTile("十字键", DirectionPad(false), DirectionPad(true)),
                MappingTile("双摇杆", Keycaps(false, true, "L", "R"), Keycaps(true, true, "L", "R")), 1, 1));
            detail.Children.Add(Text(ps ? "HOME 键仅用于检测。C 键操作见上方的 PS 触摸板设置。" : "HOME 和 C 键仅用于检测。", 12, false, AppPalette.Muted));
        };
        page.Children.Add(presets);
        page.Children.Add(nativeLayout);
        page.Children.Add(touchpad);
        live.pairHint = Card(Text("Joy-Con 2 左右合并为一只手柄。左侧控制方向键和左摇杆，右侧控制 ABXY 和右摇杆。两侧的 SL、SR 分别对应 L、R。", 14), 18);
        page.Children.Add(live.pairHint);
        rearEditor = new(this);
        page.Children.Add(rearEditor.View);
        page.Children.Add(ScreenshotMappingRow());
        var deadzone = new StackPanel { Spacing = 10, Children = { Text("摇杆死区", 17, true), Text("松开摇杆观察中心偏移。调整时比较原始幅度与游戏收到的输出幅度。", 12, false, AppPalette.Muted) } };
        var value = Text($"{settings.Deadzone:P0}", 14, true, AppPalette.AccentText);
        var slider = new Slider { Minimum = 0, Maximum = 30, StepFrequency = 1, Value = settings.Deadzone * 100, Header = "中心死区（0–30%）" };
        slider.ValueChanged += (_, args) => { settings.Deadzone = args.NewValue / 100; value.Text = $"{settings.Deadzone:P0}"; ScheduleSave(); };
        deadzone.Children.Add(value); deadzone.Children.Add(slider); deadzone.Children.Add(live.deadzonePreview); page.Children.Add(Card(deadzone, 24));
        page.Children.Add(otherButtons);
    }

    private static string TouchpadLabel(TouchpadAction action) => action switch {
        TouchpadAction.Click => "按下触摸板",
        TouchpadAction.SwipeUp => "向上滑动",
        TouchpadAction.SwipeDown => "向下滑动",
        TouchpadAction.SwipeLeft => "向左滑动",
        TouchpadAction.SwipeRight => "向右滑动",
        _ => "不映射"
    };

    private Border TouchpadMapping()
    {
        var choice = new ComboBox { Name = "TouchpadC", Width = 158, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(choice, "C 键对应的 PS 触摸板操作");
        var hint = Text("", 13, false, AppPalette.Muted);
        void Describe(TouchpadAction action) => hint.Text = action switch {
            TouchpadAction.Click => "按 C 就像按下 PS 手柄中间的触摸板，长按也有效。部分游戏用它打开地图或菜单。",
            TouchpadAction.None => "C 键仅用于检测，游戏不会收到触摸板操作。",
            _ => $"每按一次 C，模拟手指在触摸板上{TouchpadLabel(action)}一次。长按不重复，游戏需支持该手势。"
        };
        foreach (var action in new[] { TouchpadAction.Click, TouchpadAction.SwipeUp, TouchpadAction.SwipeDown,
            TouchpadAction.SwipeLeft, TouchpadAction.SwipeRight, TouchpadAction.None }) {
            var item = new ComboBoxItem { Tag = action, Content = TouchpadLabel(action) };
            choice.Items.Add(item);
            if (settings.TouchpadC == action) choice.SelectedItem = item;
        }
        Describe(settings.TouchpadC);
        choice.SelectionChanged += (_, _) => {
            if (choice.SelectedItem is not ComboBoxItem { Tag: TouchpadAction action }) return;
            settings.TouchpadC = action;
            Describe(action);
            ScheduleSave();
        };
        return Card(ConnectionRow(new StackPanel { Spacing = 5, Children = {
            Text("PS 触摸板 · C 键", 16, true), hint
        } }, choice), 18);
    }

    private Border LayoutCard(ButtonLayout layout)
    {
        var choice = new RadioButton { GroupName = "LayoutMapping", IsChecked = settings.LayoutFor(CurrentOutputMode) == layout, FontSize = 17 };
        live.layoutOptions.Add(layout, choice);
        var example = Text("", 12, true, AppPalette.AccentText);
        var caption = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { choice, example } };
        var output = new Border();
        var card = Card(ConnectionRow(caption, output), 16);
        live.layoutCards.Add(layout, (card, example, output));
        choice.Checked += (_, _) => ChangeLayout(layout);
        card.Tapped += (_, _) => choice.IsChecked = true;
        return card;
    }

    private static Grid ButtonDiamond(GameOutputMode mode, ButtonLayout layout)
    {
        var grid = new Grid { Width = 102, Height = 102, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 3; i++) { grid.RowDefinitions.Add(new()); grid.ColumnDefinitions.Add(new()); }
        RearButtonTarget[] buttons = [RearButtonTarget.X, RearButtonTarget.Y, RearButtonTarget.A, RearButtonTarget.B];
        var coordinates = new[] { (0, 1), (1, 0), (1, 2), (2, 1) };
        for (int i = 0; i < 4; i++) {
            var text = Text(FaceTarget(mode, layout, buttons[i]), 13, true, AppPalette.AccentText); text.HorizontalAlignment = HorizontalAlignment.Center; text.VerticalAlignment = VerticalAlignment.Center;
            var key = new Border { Width = 31, Height = 31, CornerRadius = new(16), Background = Brush(AppPalette.SoftStrong), Child = text };
            Grid.SetRow(key, coordinates[i].Item1); Grid.SetColumn(key, coordinates[i].Item2); grid.Children.Add(key);
        }
        return grid;
    }

    private static Border MappingTile(string label, FrameworkElement source, FrameworkElement output)
    {
        var bridge = new Grid { ColumnSpacing = 12, Margin = new(0, 7, 0, 0) };
        bridge.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        bridge.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        bridge.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        source.HorizontalAlignment = output.HorizontalAlignment = HorizontalAlignment.Center;
        bridge.Children.Add(source);
        var arrow = new FontIcon { Glyph = "\uE72A", FontFamily = new("Segoe Fluent Icons"), FontSize = 17, Foreground = Brush("999999"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(arrow, 1); bridge.Children.Add(arrow); Grid.SetColumn(output, 2); bridge.Children.Add(output);
        return new Border { Background = Brush("F7F7F7"), CornerRadius = new(12), Padding = new(16, 13, 16, 15),
            Child = new StackPanel { Spacing = 4, Children = { Text(label, 12, true, "666666"), bridge } } };
    }

    private static StackPanel Keycaps(bool output, bool round, params string[] labels)
    {
        var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var label in labels) {
            var text = Text(label, label.Length > 3 ? 11 : 13, true, output ? "FFFFFF" : "454545");
            text.HorizontalAlignment = HorizontalAlignment.Center; text.VerticalAlignment = VerticalAlignment.Center;
            var key = new Border { Width = label.Length > 3 ? 54 : 40, Height = 36, CornerRadius = new(round ? 18 : 8),
                Background = Brush(output ? AppPalette.Accent : "FFFFFF"), BorderBrush = Brush(output ? AppPalette.Accent : "DEDEDE"), BorderThickness = new(1), Child = text };
            pair.Children.Add(key);
        }
        return pair;
    }

    private static Viewbox DirectionPad(bool output)
    {
        var canvas = new Microsoft.UI.Xaml.Controls.Canvas { Width = 44, Height = 44 };
        var path = (Microsoft.UI.Xaml.Shapes.Path)Microsoft.UI.Xaml.Markup.XamlReader.Load("<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='M 16 2 Q 14 2 14 4 L 14 14 L 4 14 Q 2 14 2 16 L 2 28 Q 2 30 4 30 L 14 30 L 14 40 Q 14 42 16 42 L 28 42 Q 30 42 30 40 L 30 30 L 40 30 Q 42 30 42 28 L 42 16 Q 42 14 40 14 L 30 14 L 30 4 Q 30 2 28 2 Z'/>");
        path.Fill = Brush(output ? AppPalette.Accent : "FFFFFF"); path.Stroke = Brush(output ? AppPalette.Accent : "DEDEDE"); path.StrokeThickness = 1;
        canvas.Children.Add(path);
        var center = Text("+", 19, true, output ? "FFFFFF" : "666666"); center.Width = center.Height = 44; center.TextAlignment = TextAlignment.Center;
        center.VerticalAlignment = VerticalAlignment.Center; center.Padding = new(0, 7, 0, 0); canvas.Children.Add(center);
        return new Viewbox { Width = 44, Height = 40, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
    }

    private void UpdateMappingSummary()
    {
        RefreshScreenshotMapping();
        rearEditor?.Refresh();
        var mode = CurrentOutputMode;
        var selectedLayout = settings.LayoutFor(mode);
        foreach (var cached in cachedPages.Values) {
            if (cached.Live.layoutMode != mode) {
                cached.Live.layoutMode = mode;
                cached.Live.renderLayout?.Invoke(mode);
            }
            if (cached.Live.layoutOptions.Count == 0) continue;
            cached.Live.mappingExample.Text = MappingExample();
            foreach (var (layout, option) in cached.Live.layoutOptions) option.IsChecked = selectedLayout == layout;
            foreach (var (layout, card) in cached.Live.layoutCards) {
                bool selected = selectedLayout == layout;
                card.Surface.BorderBrush = Brush(selected ? AppPalette.Accent : AppPalette.Border);
                card.Surface.Background = Brush(selected ? AppPalette.Soft : "FFFFFF");
            }
        }
    }
    private Grid MappingPreview()
    {
        var row = new Grid { ColumnSpacing = 20 };
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var label = new StackPanel { Spacing = 2, Children = { Text("按键布局", 14, true), live.mappingExample } }; label.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(label);
        var choices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var layout in new[] { ButtonLayout.Labels, ButtonLayout.Positions }) {
            var option = new RadioButton { GroupName = "LayoutOverview",
                Style = (Style)Application.Current.Resources["LayoutPresetOptionStyle"], IsChecked = settings.LayoutFor(CurrentOutputMode) == layout };
            option.Checked += (_, _) => ChangeLayout(layout);
            live.layoutOptions.Add(layout, option); choices.Children.Add(option);
        }
        var group = new Border { Background = Brush("F6F6F6"), CornerRadius = new(12), Padding = new(4), Child = choices };
        Grid.SetColumn(group, 1); row.Children.Add(group);
        var controls = live;
        controls.renderLayout = mode => {
            group.Visibility = mode == GameOutputMode.Switch2Pro ? Visibility.Collapsed : Visibility.Visible;
            foreach (var (layout, option) in controls.layoutOptions) {
                string name = mode.LayoutName(layout);
                string hint = $"{name} 布局，手柄 A 对应游戏 {FaceTarget(mode, layout)}";
                option.Content = name;
                AutomationProperties.SetName(option, hint);
                ToolTipService.SetToolTip(option, hint);
            }
        };
        bool? stacked = null;
        row.SizeChanged += (_, args) => {
            bool narrow = args.NewSize.Width < 460;
            if (stacked == narrow) return;
            stacked = narrow; row.RowDefinitions.Clear();
            if (narrow) {
                row.RowDefinitions.Add(new() { Height = GridLength.Auto }); row.RowDefinitions.Add(new() { Height = GridLength.Auto });
                Grid.SetColumnSpan(label, 2); Grid.SetColumn(group, 0); Grid.SetColumnSpan(group, 2); Grid.SetRow(group, 1);
                row.RowSpacing = 12; group.HorizontalAlignment = HorizontalAlignment.Left;
            } else {
                Grid.SetColumnSpan(label, 1); Grid.SetColumnSpan(group, 1); Grid.SetRow(group, 0); Grid.SetColumn(group, 1);
                row.RowSpacing = 0; group.HorizontalAlignment = HorizontalAlignment.Right;
            }
        };
        return row;
    }

    // The diagram and examples use the same mapping as the live input and back-button preview.
    private static string FaceTarget(GameOutputMode mode, ButtonLayout layout, RearButtonTarget button = RearButtonTarget.A) =>
        mode == GameOutputMode.Switch2Pro ? button.ToString() :
        XboxLabels(ControllerProtocol.PreviewButton(button, layout), mode == GameOutputMode.DualSenseExperimental);

    private string MappingExample() => CurrentOutputMode == GameOutputMode.Switch2Pro ?
        "Nintendo 原生布局 · 按键与手柄一致" :
        "手柄 A  →  游戏 " + FaceTarget(CurrentOutputMode, settings.LayoutFor(CurrentOutputMode));

    private void UpdateDeadzonePreview(ControllerInput? input)
    {
        static double Magnitude(Stick stick) => Math.Sqrt(stick.X * stick.X + stick.Y * stick.Y);
        live.deadzonePreview.Text = input is null ? "连接手柄后，拨动摇杆查看实时输入和输出。" :
            $"左摇杆   {Magnitude(input.UnfilteredLeft):P1} → {Magnitude(input.Left):P1}      右摇杆   {Magnitude(input.UnfilteredRight):P1} → {Magnitude(input.Right):P1}";
    }
}
