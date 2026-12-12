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
    private void BuildTestPage()
    {
        title.Text = "手柄测试"; subtitle.Text = "查看物理输入、映射结果和游戏输出。";
        var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var instructions = new StackPanel { Spacing = 10, Children = {
            ConnectionRow(statusText, connectButton), quick, inputText, xboxButtons } };
        page.Children.Add(Card(instructions, 18));
        controllerView.Height = 300;
        var model = Card(controllerView, 10);
        page.Children.Add(model);
        var trail = new CheckBox { Content = "显示摇杆轨迹", IsChecked = leftPlot.ShowTrail };
        trail.Checked += (_, _) => leftPlot.ShowTrail = rightPlot.ShowTrail = true;
        trail.Unchecked += (_, _) => leftPlot.ShowTrail = rightPlot.ShowTrail = false;
        var clear = new Button { Content = "清空轨迹" };
        clear.Click += (_, _) => { leftPlot.Clear(); rightPlot.Clear(); };
        page.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { trail, clear } });
        page.Children.Add(Text("● 原始输入    ○ 死区处理后输出", 12, false, AppPalette.Muted));
        page.Children.Add(Columns(StickCard("左摇杆", leftPlot, leftValues, leftOutput, leftOffset), StickCard("右摇杆", rightPlot, rightValues, rightOutput, rightOffset), 1, 1));
        page.Children.Add(Columns(TriggerCard("ZL · 左扳机", leftTrigger, live.leftTriggerState), TriggerCard("ZR · 右扳机", rightTrigger, live.rightTriggerState), 1, 1));
        page.Children.Add(Text("中心偏移请在松开摇杆后观察；数字扳机只有按下和松开两种状态。", 12, false, AppPalette.Muted));

        var rumble = (FrameworkElement)RumbleTestCard();
        var motionCard = (FrameworkElement)MotionTestCard();
        void Jump(string label, FrameworkElement destination)
        {
            var link = new Button { Content = label };
            link.Click += (_, _) => destination.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
            quick.Children.Add(link);
        }
        Jump("按键和摇杆", model); Jump("震动", rumble); Jump("六轴", motionCard);
        page.Children.Add(rumble); page.Children.Add(motionCard);
        var top = new HyperlinkButton { Content = "回到顶部" };
        top.Click += (_, _) => { pageScroll.ChangeView(null, 0, null, true); connectButton.Focus(FocusState.Programmatic); };
        page.Children.Add(top);
    }

    private void UpdateTestInput(ControllerInput? state)
    {
        inputText.Text = state is null ? "尚未接收输入 · 连接后自动开始检测" : $"● 正在接收 · {controller.Info.Hertz:F1} Hz · {controller.Info.Reports:N0} 份报告";
        leftPlot.Update(state?.UnfilteredLeft, state?.Left, settings.Deadzone); rightPlot.Update(state?.UnfilteredRight, state?.Right, settings.Deadzone);
        live.leftTriggerState.Text = state is null ? "等待输入" : state.Xbox.LeftTrigger > 0 ? "已按下" : "未按下";
        live.rightTriggerState.Text = state is null ? "等待输入" : state.Xbox.RightTrigger > 0 ? "已按下" : "未按下";
        leftTrigger.Value = state?.Xbox.LeftTrigger ?? 0; rightTrigger.Value = state?.Xbox.RightTrigger ?? 0;
        var recent = state is null ? null : controller.RecentPress;
        bool hasKeys = state is not null && (state.LeftButtons | state.RightButtons | state.ExtraButtons) != 0;
        var pressed = hasKeys ? state : recent;
        xboxButtons.Text = pressed is null ? "按下任意按键，松开后保留最近记录 1 秒。" :
            (hasKeys ? "手柄 " : "最近按下 ") + PhysicalLabels(pressed) +
            "  →  逻辑键 " + XboxLabels(pressed.Xbox) + (CurrentOutputMode == GameOutputMode.DualSenseExperimental ?
                "  →  DualSense " + XboxLabels(pressed.Xbox, true) : "  →  Xbox " + XboxLabels(pressed.Xbox));
        if (hasKeys && recent is not null && !ReferenceEquals(recent, state))
            xboxButtons.Text += "\n最近按下 " + PhysicalLabels(recent);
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
    private static readonly string[] Keys = ["A","B","X","Y","L","R","ZL","ZR","−","+","LS","RS","↑","↓","←","→","HOME","截图","GL","GR","C"];
    private static string PhysicalLabels(ControllerInput input) => string.Join(" + ", Keys.Where(key => ControllerProtocol.IsPressed(key, input)));
    private static string XboxLabels(XboxReport input, bool dualSense = false)
    {
        var pressed = new List<string>();
        foreach (var (mask, label) in new (ushort, string)[] { (0x1000,"A"),(0x2000,"B"),(0x4000,"X"),(0x8000,"Y"),(0x100,"LB"),(0x200,"RB"),(0x10,"Start"),(0x20,"Back"),(0x40,"LS"),(0x80,"RS"),(1,"↑"),(2,"↓"),(4,"←"),(8,"→") })
            if ((input.Buttons & mask) != 0) pressed.Add(label);
        if (input.LeftTrigger > 0) pressed.Add("LT"); if (input.RightTrigger > 0) pressed.Add("RT");
        if (dualSense) for (int i = 0; i < pressed.Count; i++) pressed[i] = pressed[i] switch {
            "A" => "×", "B" => "○", "X" => "□", "Y" => "△", "LB" => "L1", "RB" => "R1",
            "LT" => "L2", "RT" => "R2", "LS" => "L3", "RS" => "R3", "Start" => "Options", "Back" => "Create", _ => pressed[i]
        };
        return pressed.Count == 0 ? "未映射" : string.Join(" + ", pressed);
    }
}
