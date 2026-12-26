using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using NS2Pro.App.Services;
using NS2Pro.Core;
using System.Diagnostics;
using Key = NS2Pro.Core.RearButtonTarget;

namespace NS2Pro.App;

public sealed partial class MainWindow
{
    // All edits, including a new recording, remain local until the dialog is accepted.
    private sealed class MacroEditor : IDisposable
    {
        private const int RecordingSeconds = 30;
        private readonly MainWindow owner;
        private readonly List<MacroStep> steps;
        private readonly ComboBox trigger = new() { Name = "MacroTrigger", HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly Button record = new() { Name = "RecordMacro", Content = "用手柄录制" };
        private readonly TextBlock status = Text("", 12, false, AppPalette.Muted);
        private readonly TextBlock summary = Text("", 13, true);
        private readonly Button add = new() { Name = "AddMacroStep", Content = "＋ 添加一步" };
        private readonly Button up = new() { Name = "MoveMacroStepUp", Content = "上移" };
        private readonly Button down = new() { Name = "MoveMacroStepDown", Content = "下移" };
        private readonly Button remove = new() { Name = "DeleteMacroStep", Content = "删除" };
        private readonly ContentControl editing = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        private readonly ListView sequence = new() { Name = "MacroSequence", Height = 106,
            SelectionMode = ListViewSelectionMode.Single, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        private readonly Dictionary<Key, ToggleButton> buttons = [];
        private readonly NumberBox hold = Timing("MacroHold", "按住时间（毫秒）", RearMacro.MinHold, RearMacro.MaxHold);
        private readonly NumberBox gap = Timing("MacroGap", "松开后等待（毫秒）", 0, RearMacro.MaxGap);
        private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
        private MacroCapture? capture;
        private long started;
        private bool updating;
        private int current;
        public ContentDialog Dialog { get; }
        public RearMacro Value => new(steps.ToArray(), trigger.SelectedIndex == 1);

        public MacroEditor(MainWindow owner, string paddle, RearMacro? original)
        {
            this.owner = owner;
            steps = original is null ? [new([])] : [.. original.Steps];
            trigger.Items.Add("按下执行一次");
            trigger.Items.Add("按住循环，松开停止");
            trigger.SelectedIndex = original?.Repeat == true ? 1 : 0;
            AutomationProperties.SetName(trigger, "触发方式");
            AutomationProperties.SetName(sequence, "按键顺序");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            summary.VerticalAlignment = VerticalAlignment.Center;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { up, down, remove, add } };
            var timing = new Grid { ColumnSpacing = 12 };
            timing.ColumnDefinitions.Add(new());
            timing.ColumnDefinitions.Add(new());
            Grid.SetColumn(gap, 1);
            timing.Children.Add(hold);
            timing.Children.Add(gap);
            editing.Content = new StackPanel { Spacing = 10, Children = {
                ConnectionRow(summary, actions),
                new Border { BorderThickness = new(1), BorderBrush = Brush(AppPalette.Border),
                    CornerRadius = new(8), Child = sequence },
                Text($"按手柄标识选键，每步最多同时按 {RearMacro.MaxButtons} 个键，最多 {RearMacro.MaxSteps} 步。", 12, false, AppPalette.Muted),
                KeyRow(Key.A, Key.B, Key.X, Key.Y, Key.L, Key.R, Key.ZL, Key.ZR),
                KeyRow(Key.Up, Key.Down, Key.Left, Key.Right, Key.LS, Key.RS, Key.Minus, Key.Plus),
                timing
            } };
            ToolTipService.SetToolTip(gap, $"0–{RearMacro.MaxGap} 毫秒。设为 0 时，相邻步骤中相同的按键会一直按住。");
            Dialog = new() {
                Title = $"{paddle} · 自定义宏", PrimaryButtonText = "保存宏",
                PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
                SecondaryButtonText = original is null ? "" : "移除宏", CloseButtonText = "取消",
                Content = new StackPanel { Spacing = 10, MinWidth = Math.Clamp(owner.Content.XamlRoot.Size.Width - 120, 340, 434),
                    Children = { ConnectionRow(trigger, record), status, editing } }
            };
            Dialog.Closing += (_, _) => CancelRecording();
            timer.Tick += (_, _) => UpdateRecording();
            record.Click += (_, _) => {
                if (capture is null) StartRecording();
                else FinishRecording();
            };
            add.Click += (_, _) => { steps.Insert(current + 1, new([])); Reload(current + 1); };
            remove.Click += (_, _) => {
                steps.RemoveAt(current);
                if (steps.Count == 0) steps.Add(new([]));
                Reload(Math.Min(current, steps.Count - 1));
            };
            up.Click += (_, _) => Move(-1);
            down.Click += (_, _) => Move(1);
            sequence.SelectionChanged += (_, _) => {
                if (updating) return;
                if (sequence.SelectedIndex < 0) sequence.SelectedIndex = current;
                else SelectStep(sequence.SelectedIndex);
            };
            hold.ValueChanged += (_, _) => TimingChanged(hold);
            gap.ValueChanged += (_, _) => TimingChanged(gap);
            Reload(0);
            RefreshConnection();
            Hint();
        }

        private static NumberBox Timing(string name, string title, int min, int max)
        {
            var box = new NumberBox { Name = name, Header = title, Minimum = min, Maximum = max,
                SmallChange = 10, LargeChange = 100, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            ToolTipService.SetToolTip(box, $"{min}–{max} 毫秒");
            return box;
        }

        private static string Label(Key key) => key switch {
            Key.Up => "↑", Key.Down => "↓", Key.Left => "←", Key.Right => "→",
            Key.Minus => "−", Key.Plus => "＋", _ => key.ToString()
        };
        private static string Chord(MacroStep step) => step.Buttons.Length == 0
            ? "请在下方选键" : string.Join(" + ", step.Buttons.Select(Label));
        public static string Summary(RearMacro macro) => string.Join("  →  ", macro.Steps.Take(6).Select(Chord))
            + (macro.Steps.Length > 6 ? "  …" : "");

        private Grid KeyRow(params Key[] keys)
        {
            var row = new Grid { ColumnSpacing = 6 };
            foreach (var key in keys) {
                var button = new ToggleButton { Name = "MacroKey" + key, Content = Label(key), Padding = new(0),
                    HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0, Height = 32 };
                button.Checked += (_, _) => { if (!updating) ToggleKey(key); };
                button.Unchecked += (_, _) => { if (!updating) ToggleKey(key); };
                Grid.SetColumn(button, row.ColumnDefinitions.Count);
                row.ColumnDefinitions.Add(new());
                row.Children.Add(button);
                buttons.Add(key, button);
            }
            return row;
        }

        private void ToggleKey(Key key)
        {
            var step = steps[current];
            var selected = step.Buttons.ToList();
            if (!selected.Remove(key)) {
                var opposite = key switch {
                    Key.Up => Key.Down, Key.Down => Key.Up, Key.Left => Key.Right, Key.Right => Key.Left, _ => Key.None
                };
                selected.Remove(opposite);
                if (selected.Count >= RearMacro.MaxButtons) {
                    updating = true;
                    buttons[key].IsChecked = false;
                    updating = false;
                    status.Text = $"每步最多 {RearMacro.MaxButtons} 个键，请先取消一个按键。";
                    return;
                }
                selected.Add(key);
            }
            steps[current] = step with { Buttons = selected.ToArray() };
            updating = true;
            foreach (var (target, button) in buttons) button.IsChecked = selected.Contains(target);
            updating = false;
            Hint();
            UpdateSummary();
        }

        private void TimingChanged(NumberBox box)
        {
            if (updating) return;
            var step = steps[current];
            int previous = box == hold ? step.HoldMs : step.GapMs;
            int ms = double.IsFinite(box.Value) ? (int)Math.Round(Math.Clamp(box.Value, box.Minimum, box.Maximum)) : previous;
            updating = true;
            box.Value = ms;
            updating = false;
            steps[current] = box == hold ? step with { HoldMs = ms } : step with { GapMs = ms };
            UpdateSummary();
        }

        private void Move(int offset)
        {
            int next = current + offset;
            (steps[current], steps[next]) = (steps[next], steps[current]);
            Reload(next);
        }

        private FrameworkElement Describe(int index)
        {
            var step = steps[index];
            return ConnectionRow(Text($"{index + 1:00}    {Chord(step)}", 13, true),
                Text($"按住 {step.HoldMs} ms  ·  等待 {step.GapMs} ms", 12, false, AppPalette.Muted));
        }

        private void Reload(int index)
        {
            updating = true;
            sequence.Items.Clear();
            for (int i = 0; i < steps.Count; i++)
                sequence.Items.Add(new ListViewItem { Content = Describe(i), HorizontalContentAlignment = HorizontalAlignment.Stretch });
            sequence.SelectedIndex = index;
            updating = false;
            SelectStep(index);
            if (sequence.IsLoaded) sequence.ScrollIntoView(sequence.Items[index]);
        }

        private void SelectStep(int index)
        {
            current = index;
            updating = true;
            var step = steps[index];
            hold.Value = step.HoldMs;
            gap.Value = step.GapMs;
            foreach (var (key, button) in buttons) button.IsChecked = step.Buttons.Contains(key);
            updating = false;
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            bool complete = steps.TrueForAll(step => step.Buttons.Length != 0);
            add.IsEnabled = complete && steps.Count < RearMacro.MaxSteps;
            up.IsEnabled = current > 0;
            down.IsEnabled = current + 1 < steps.Count;
            remove.IsEnabled = steps.Count > 1 || complete;
            Dialog.IsPrimaryButtonEnabled = complete && capture is null;
            int ms = steps.Sum(step => step.HoldMs + step.GapMs);
            summary.Text = complete ? $"{steps.Count} 步 · {ms / 1000.0:0.##} 秒" : $"第 {steps.FindIndex(step => step.Buttons.Length == 0) + 1} 步待选键";
            ((ListViewItem)sequence.Items[current]).Content = Describe(current);
        }

        private void Hint() => status.Text = record.IsEnabled
            ? "可手动编排，或录制一段新操作替换当前步骤。保存后生效。"
            : "可先手动编排。连接 Switch 2 Pro 后可直接录制手柄操作。";

        public void RefreshConnection()
        {
            bool ready = owner.controller.Presentation.Connected && owner.settings.Grip == ControllerGrip.Pro;
            if (!ready && capture is not null) {
                record.IsEnabled = false;
                CancelRecording();
                status.Text = "手柄输入已断开，录制前的步骤已保留。";
                return;
            }
            if (record.IsEnabled == ready) return;
            record.IsEnabled = ready;
            Hint();
        }

        private void StartRecording()
        {
            capture = owner.controller.BeginMacroCapture();
            if (capture is null) { status.Text = "暂时没有收到手柄输入，请确认连接后重试。"; return; }
            editing.IsEnabled = trigger.IsEnabled = false;
            Dialog.IsPrimaryButtonEnabled = Dialog.IsSecondaryButtonEnabled = false;
            record.Content = "停止录制";
            started = Stopwatch.GetTimestamp();
            timer.Start();
            UpdateRecording();
        }

        private void UpdateRecording()
        {
            if (capture is null) return;
            if (capture.Cancelled) { CancelRecording(); return; }
            int remaining = RecordingSeconds - (int)Stopwatch.GetElapsedTime(started).TotalSeconds;
            if (remaining <= 0 || capture.IsFull) { FinishRecording(); return; }
            status.Text = $"录制中 · {capture.Count} / {RearMacro.MaxSteps} 步 · 剩余 {remaining} 秒。先松开所有键，再按下组合。游戏输入已暂停。";
        }

        private void FinishRecording()
        {
            if (capture is null) return;
            var recorded = capture.Finish();
            bool warning = capture.InvalidInput;
            bool cancelled = capture.Cancelled;
            EndRecording();
            if (cancelled || recorded.Length == 0) {
                status.Text = cancelled ? "录制已中断，原步骤已保留。" : "未录到有效按键，原步骤已保留。";
                return;
            }
            steps.Clear();
            steps.AddRange(recorded);
            Reload(0);
            status.Text = warning ? "部分按键组合或时长超出限制，请检查录制结果。" :
                $"已录制 {steps.Count} 步。松开所有按键后恢复游戏输入，保存后生效。";
        }

        public void CancelRecording()
        {
            if (capture is null) return;
            EndRecording();
            status.Text = "录制已取消，原步骤已保留。";
        }

        private void EndRecording()
        {
            timer.Stop();
            capture?.Dispose();
            capture = null;
            editing.IsEnabled = trigger.IsEnabled = true;
            Dialog.IsSecondaryButtonEnabled = true;
            record.Content = "用手柄录制";
            UpdateSummary();
        }

        public void Dispose()
        {
            timer.Stop();
            capture?.Dispose();
            capture = null;
        }
    }
}
