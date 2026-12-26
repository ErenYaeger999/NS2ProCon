using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NS2Pro.App.Services;
using NS2Pro.Core;
using Windows.System;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    private RearButtonEditor? rearEditor;

    private sealed class RearButtonEditor
    {
        private readonly MainWindow owner;
        private readonly RearControl left = new("GL", "左背键");
        private readonly RearControl right = new("GR", "右背键");
        private readonly Button reset = new() { Name = "ResetRearButtons", Content = "清空背键" };
        private readonly TextBlock hint = Text("", 12, false, AppPalette.Muted);
        private RearButtonCapture? capture;
        private RearControl? recording;
        private MacroEditor? editor;
        private bool updating;
        private (RearButtonMapping, RearMacro?, RearMacro?, ButtonLayout, GameOutputMode, bool, RearControl?)? displayed;
        public Border View { get; }

        public RearButtonEditor(MainWindow owner)
        {
            this.owner = owner;
            var title = Text("背键映射", 17, true);
            title.VerticalAlignment = VerticalAlignment.Center;
            var content = new StackPanel { Spacing = 12, Children = {
                ConnectionRow(title, reset), Columns(left.Panel, right.Panel, 1, 1), hint
            } };
            View = Card(content, 20);
            AutomationProperties.SetLiveSetting(hint, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            AutomationProperties.SetName(reset, "清空 GL 和 GR 的绑定");
            reset.Click += (_, _) => {
                owner.settings.SetRearMacro(true, null);
                owner.settings.SetRearMacro(false, null);
                Set(default);
            };
            View.KeyDown += (_, args) => {
                if (args.Key == VirtualKey.Escape && capture is not null) { Cancel(); args.Handled = true; }
            };
            foreach (var row in new[] { left, right }) {
                row.Choice.SelectionChanged += (_, _) => {
                    if (!updating && row.Choice.SelectedItem is ComboBoxItem { Tag: RearButtonTarget target })
                        Bind(row, target);
                };
                row.Record.Click += async (_, _) => await RecordAsync(row);
                row.Macro.Click += async (_, _) => await EditMacroAsync(row);
            }
            Refresh();
        }

        private void Bind(RearControl row, RearButtonTarget target)
        {
            owner.settings.SetRearMacro(row == left, null);
            var mapping = owner.settings.RearButtons;
            Set(row == left ? mapping with { GL = target } : mapping with { GR = target });
        }

        private void Set(RearButtonMapping mapping)
        {
            owner.settings.RearButtons = mapping;
            owner.SaveSettings();
            Refresh();
        }

        private async Task EditMacroAsync(RearControl row)
        {
            if (capture is not null || editor is not null) return;
            bool isLeft = row == left;
            var original = isLeft ? owner.settings.MacroGL : owner.settings.MacroGR;
            using var draft = new MacroEditor(owner, row.Name, original);
            editor = draft;
            try {
                var result = await owner.ShowDialogAsync(draft.Dialog);
                if (owner.exiting || result == ContentDialogResult.None) return;
                owner.settings.SetRearMacro(isLeft, result == ContentDialogResult.Primary ? draft.Value : null);
                owner.SaveSettings();
                Refresh();
            } finally { editor = null; }
        }

        public void Refresh()
        {
            var settings = owner.settings;
            var state = owner.controller.Presentation;
            editor?.RefreshConnection();
            if (!state.Connected && capture is not null) { Cancel(); return; }
            var mapping = settings.RearButtons;
            var key = (mapping, settings.MacroGL, settings.MacroGR, settings.LayoutFor(state.Mode), state.Mode, state.Connected, recording);
            if (displayed == key) return;
            updating = true;
            try {
                left.Refresh(mapping.GL, settings.MacroGL, settings.LayoutFor(state.Mode), state, recording);
                right.Refresh(mapping.GR, settings.MacroGR, settings.LayoutFor(state.Mode), state, recording);
                reset.IsEnabled = capture is null && (mapping != default || settings.MacroGL is not null || settings.MacroGR is not null);
                hint.Text = recording is not null ?
                    $"正在录入 {recording.Name}。先松开所有按键，再按下并松开一个游戏按键。录入期间暂停游戏输入，按 Esc 取消。" :
                    settings.MacroGL is not null || settings.MacroGR is not null ? "选择单键或重新录入单键会替换该背键的宏。宏中的按键跟随当前布局。" :
                    state.Nintendo ? "未绑定时保留 GL、GR 原键。绑定单键或宏后，只输出设置的按键。" :
                    "可绑定单键，也可用宏组合多个按键、安排连招。连接手柄后支持直接录制。";
                displayed = key;
            } finally { updating = false; }
        }

        public void ShowPress(ControllerInput? input)
        {
            left.ShowPress(input);
            right.ShowPress(input);
        }

        public void Cancel()
        {
            editor?.CancelRecording();
            if (capture is null) return;
            var pending = capture;
            capture = null;
            recording = null;
            pending.Dispose();
            Refresh();
        }

        private async Task RecordAsync(RearControl row)
        {
            if (capture is not null) { Cancel(); return; }
            using var pending = owner.controller.BeginRearButtonCapture();
            if (pending is null) { hint.Text = "暂时没有收到手柄输入，请确认连接后重试。"; return; }
            capture = pending;
            recording = row;
            string? message = null;
            try {
                Refresh();
                var target = await pending.Result.WaitAsync(TimeSpan.FromSeconds(20));
                // Ignore a late completion after navigation, loss of focus or a second attempt.
                if (capture != pending) return;
                if (target != RearButtonTarget.None && owner.controller.Info.Phase == ConnectionPhase.Connected)
                    Bind(row, target);
                else message = "录入已取消，原来的绑定已保留。";
            } catch (TimeoutException) { message = "20 秒内未录入单个游戏按键，原来的绑定已保留。"; }
            finally {
                if (capture == pending) {
                    Cancel();
                    if (message is not null) hint.Text = message;
                }
            }
        }
    }

    private sealed class RearControl
    {
        public string Name { get; }
        public Border Panel { get; }
        public ComboBox Choice { get; } = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        public Button Record { get; } = new();
        public Button Macro { get; } = new() { Padding = new(10, 5, 10, 6) };
        private readonly TextBlock preview = Text("", 12, true, AppPalette.AccentText);
        private readonly Border paddle = new() { Background = Brush("41494E"), CornerRadius = new(5), Width = 47, Height = 24 };
        private bool pressed;

        public RearControl(string name, string label)
        {
            Name = name;
            Choice.Name = "Rear" + name;
            Choice.MinWidth = 0;
            Record.Name = "Record" + name;
            Macro.Name = "Macro" + name;
            preview.Name = "Preview" + name;
            AutomationProperties.SetName(Choice, $"{label} {name} 绑定的实体按键");
            foreach (var target in Enum.GetValues<RearButtonTarget>())
                Choice.Items.Add(new ComboBoxItem { Tag = target, Content = TargetLabel(target) });
            var letters = Text(name, 12, true, "FFFFFF");
            letters.HorizontalAlignment = HorizontalAlignment.Center;
            letters.VerticalAlignment = VerticalAlignment.Center;
            paddle.RenderTransform = new SkewTransform { AngleX = name == "GL" ? -14 : 14, CenterY = 12 };
            var cap = new Grid { Margin = new(3, 0, 3, 0), Children = { paddle, letters } };
            var heading = Text(label, 14, true);
            heading.VerticalAlignment = VerticalAlignment.Center;
            preview.VerticalAlignment = VerticalAlignment.Center;
            preview.TextAlignment = TextAlignment.Right;
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { cap, heading } };
            Panel = new Border { Background = Brush("F7F7F7"), CornerRadius = new(11), Padding = new(15),
                Child = new StackPanel { Spacing = 12, Children = {
                    ConnectionRow(title, preview),
                    ConnectionRow(Choice, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Record, Macro } })
                } } };
        }

        public void ShowPress(ControllerInput? input)
        {
            bool down = ControllerProtocol.IsPressed(Name, input);
            if (pressed == down) return;
            pressed = down;
            paddle.Background = Brush(down ? AppPalette.Accent : "41494E");
        }

        public void Refresh(RearButtonTarget target, RearMacro? macro, ButtonLayout layout, ConnectionPresentation state, RearControl? recording)
        {
            bool listening = recording == this;
            Record.IsEnabled = state.Connected && (recording is null || listening);
            Record.Content = listening ? "取消录入" : "按键录入";
            AutomationProperties.SetName(Record, listening ? $"取消录入 {Name}" : $"用手柄为 {Name} 录入按键");
            Choice.IsEnabled = Macro.IsEnabled = recording is null;
            Choice.SelectedItem = macro is null ? Choice.Items.Cast<ComboBoxItem>().First(item => Equals(item.Tag, target)) : null;
            Choice.PlaceholderText = macro is null ? "" : "已绑定宏";
            Macro.Content = macro is null ? "自定义宏" : "编辑宏";
            AutomationProperties.SetName(Macro, $"{Name} {Macro.Content}");
            ToolTipService.SetToolTip(Macro, macro is null ? "编排按键和时间，或用手柄录制" : MacroEditor.Summary(macro));
            preview.Foreground = Brush(macro is null && target == RearButtonTarget.None && !listening ? AppPalette.Muted : AppPalette.AccentText);
            if (listening) preview.Text = "等待按键…";
            else if (macro is not null) preview.Text = $"{macro.Steps.Length} 步 · {(macro.Repeat ? "按住循环" : "执行一次")}";
            else if (target == RearButtonTarget.None) preview.Text = state.Nintendo ? "原键 " + Name : "仅检测";
            else if (target is RearButtonTarget.Up or RearButtonTarget.Down or RearButtonTarget.Left or RearButtonTarget.Right)
                preview.Text = "游戏方向 " + XboxLabels(ControllerProtocol.PreviewButton(target, layout));
            else {
                var report = ControllerProtocol.PreviewButton(target, layout);
                var source = target switch { RearButtonTarget.Plus => "+", RearButtonTarget.Minus => "−", _ => target.ToString() };
                string result = state.Nintendo ? source : XboxLabels(report, state.PlayStation);
                preview.Text = source == result ? "游戏 " + result : source + "  →  " + result;
            }
            AutomationProperties.SetHelpText(Choice, preview.Text);
        }

        private static string TargetLabel(RearButtonTarget target) => target switch {
            RearButtonTarget.None => "不绑定",
            RearButtonTarget.L => "L · 左肩键", RearButtonTarget.R => "R · 右肩键",
            RearButtonTarget.ZL => "ZL · 左扳机", RearButtonTarget.ZR => "ZR · 右扳机",
            RearButtonTarget.Plus => "+ · 加号键", RearButtonTarget.Minus => "− · 减号键",
            RearButtonTarget.LS => "LS · 左摇杆按下", RearButtonTarget.RS => "RS · 右摇杆按下",
            RearButtonTarget.Up => "↑ · 十字键上", RearButtonTarget.Down => "↓ · 十字键下",
            RearButtonTarget.Left => "← · 十字键左", RearButtonTarget.Right => "→ · 十字键右",
            _ => target.ToString()
        };
    }
}
