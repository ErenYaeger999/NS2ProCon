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
        title.Text = "按键映射"; subtitle.Text = "设置背键和 ABXY 布局，更改立即生效。";
        rearEditor = new(this);
        page.Children.Add(rearEditor.View);
        page.Children.Add(ConnectionRow(Text("ABXY 布局", 17, true), live.mappingExample));
        page.Children.Add(Columns(LayoutCard(ButtonLayout.Labels), LayoutCard(ButtonLayout.Positions), 1, 1));
        var detail = new StackPanel { Spacing = 14, Children = { Text("通用映射", 17, true), Text("NS2Pro 手柄  →  游戏逻辑按键", 11, false, AppPalette.Muted) } };
        detail.Children.Add(Columns(MappingTile("肩键", Keycaps(false, false, "L", "R"), Keycaps(true, false, "LB", "RB")),
            MappingTile("扳机", Keycaps(false, false, "ZL", "ZR"), Keycaps(true, false, "LT", "RT")), 1, 1));
        detail.Children.Add(Columns(MappingTile("菜单", Keycaps(false, false, "+", "−"), Keycaps(true, false, "Start", "Back")),
            MappingTile("摇杆按下", Keycaps(false, true, "L↓", "R↓"), Keycaps(true, true, "LS", "RS")), 1, 1));
        detail.Children.Add(Columns(MappingTile("十字键", DirectionPad(false), DirectionPad(true)),
            MappingTile("双摇杆", Keycaps(false, true, "L", "R"), Keycaps(true, true, "L", "R")), 1, 1));
        detail.Children.Add(Text("增强模式会把逻辑按键转换为 DualSense 输出，图标由游戏决定。HOME、截图和 C 键仅用于检测。", 12, false, AppPalette.Muted));
        page.Children.Add(Card(detail, 24));
        var deadzone = new StackPanel { Spacing = 10, Children = { Text("摇杆死区", 17, true), Text("松开摇杆观察中心偏移。调整时比较原始幅度与游戏收到的输出幅度。", 12, false, AppPalette.Muted) } };
        var value = Text($"{settings.Deadzone:P0}", 14, true, AppPalette.AccentText);
        var slider = new Slider { Minimum = 0, Maximum = 30, StepFrequency = 1, Value = settings.Deadzone * 100, Header = "中心死区（0–30%）" };
        slider.ValueChanged += (_, args) => { settings.Deadzone = args.NewValue / 100; value.Text = $"{settings.Deadzone:P0}"; ScheduleSave(); };
        deadzone.Children.Add(value); deadzone.Children.Add(slider); deadzone.Children.Add(live.deadzonePreview); page.Children.Add(Card(deadzone, 24));
    }

    private Border LayoutCard(ButtonLayout layout)
    {
        bool nintendo = layout == ButtonLayout.Labels;
        var choice = new RadioButton { Content = nintendo ? "按字母" : "按位置", GroupName = "LayoutMapping", IsChecked = settings.Layout == layout, FontSize = 18 };
        live.layoutOptions.Add(layout, choice);
        AutomationProperties.SetName(choice, nintendo ? "按字母，字母对应，A 对应 A" : "按位置，位置对应，A 对应 B");
        var content = new StackPanel { Spacing = 15, Children = { choice,
            Text(nintendo ? "手柄 A → 游戏 A" : "手柄 A → 游戏 B", 12, true, AppPalette.AccentText) } };
        var diagrams = new Grid { ColumnSpacing = 6 };
        diagrams.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        diagrams.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        diagrams.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        diagrams.Children.Add(ButtonDiamond(false, "手柄"));
        var arrow = Text("→", 22, false, "767676"); arrow.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(arrow, 1); diagrams.Children.Add(arrow);
        var output = ButtonDiamond(!nintendo, "游戏输出"); Grid.SetColumn(output, 2); diagrams.Children.Add(output);
        content.Children.Add(diagrams);
        var card = Card(content, 22);
        live.layoutCards.Add(layout, card);
        card.BorderBrush = Brush(settings.Layout == layout ? AppPalette.Accent : AppPalette.Border);
        card.Background = Brush(settings.Layout == layout ? AppPalette.Soft : "FFFFFF");
        choice.Checked += (_, _) => ChangeLayout(layout);
        card.Tapped += (_, _) => choice.IsChecked = true;
        return card;
    }

    private static StackPanel ButtonDiamond(bool xbox, string label)
    {
        var grid = new Grid { Width = 110, Height = 110, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 3; i++) { grid.RowDefinitions.Add(new()); grid.ColumnDefinitions.Add(new()); }
        var letters = xbox ? new[] { "Y", "X", "B", "A" } : new[] { "X", "Y", "A", "B" };
        var coordinates = new[] { (0, 1), (1, 0), (1, 2), (2, 1) };
        for (int i = 0; i < 4; i++) {
            var text = Text(letters[i], 13, true, AppPalette.AccentText); text.HorizontalAlignment = HorizontalAlignment.Center; text.VerticalAlignment = VerticalAlignment.Center;
            var key = new Border { Width = 31, Height = 31, CornerRadius = new(16), Background = Brush(AppPalette.SoftStrong), Child = text };
            Grid.SetRow(key, coordinates[i].Item1); Grid.SetColumn(key, coordinates[i].Item2); grid.Children.Add(key);
        }
        return new StackPanel { Spacing = 10, Children = { grid, new TextBlock { Text = label, FontSize = 11, Foreground = Brush(AppPalette.Muted), HorizontalAlignment = HorizontalAlignment.Center } } };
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
        rearEditor?.Refresh();
        foreach (var cached in cachedPages.Values) {
            if (cached.Live.layoutOptions.Count == 0) continue;
            cached.Live.mappingExample.Text = MappingExample();
            foreach (var (layout, option) in cached.Live.layoutOptions) option.IsChecked = settings.Layout == layout;
            foreach (var (layout, card) in cached.Live.layoutCards) {
                bool selected = settings.Layout == layout;
                card.BorderBrush = Brush(selected ? AppPalette.Accent : AppPalette.Border);
                card.Background = Brush(selected ? AppPalette.Soft : "FFFFFF");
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
            bool nintendo = layout == ButtonLayout.Labels;
            var option = new RadioButton { Content = nintendo ? "按字母" : "按位置", GroupName = "LayoutOverview",
                Style = (Style)Application.Current.Resources["LayoutPresetOptionStyle"], IsChecked = settings.Layout == layout };
            AutomationProperties.SetName(option, nintendo ? "按字母，字母对应" : "按位置，位置对应");
            ToolTipService.SetToolTip(option, nintendo ? "按键字母对应" : "按键位置对应");
            option.Checked += (_, _) => ChangeLayout(layout);
            live.layoutOptions.Add(layout, option); choices.Children.Add(option);
        }
        var group = new Border { Background = Brush("F6F6F6"), CornerRadius = new(12), Padding = new(4), Child = choices };
        Grid.SetColumn(group, 1); row.Children.Add(group);
        bool? stacked = null;
        row.SizeChanged += (_, args) => {
            bool narrow = args.NewSize.Width < 410;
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

    private string MappingExample()
    {
        bool labels = settings.Layout == ButtonLayout.Labels;
        return "手柄 A  →  游戏 " + (labels ? "A" : "B") +
            (CurrentOutputMode == GameOutputMode.DualSenseExperimental ? labels ? "  →  ×" : "  →  ○" : "");
    }

    private void UpdateDeadzonePreview(ControllerInput? input)
    {
        static double Magnitude(Stick stick) => Math.Sqrt(stick.X * stick.X + stick.Y * stick.Y);
        live.deadzonePreview.Text = input is null ? "连接手柄后，拨动摇杆查看实时输入和输出。" :
            $"左摇杆   {Magnitude(input.UnfilteredLeft):P1} → {Magnitude(input.Left):P1}      右摇杆   {Magnitude(input.UnfilteredRight):P1} → {Magnitude(input.Right):P1}";
    }
}
