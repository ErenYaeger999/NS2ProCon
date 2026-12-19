using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace NS2Pro.App.Controls;

public sealed partial class ControllerFaceView
{
    private void BuildPair()
    {
        var root = new Canvas { Width = 760, Height = 918 };
        var shell = Gradient("3C454B", "22272B");
        const string cyan = "48BDEE", coral = "FF7956";
        foreach (bool left in new[] { true, false }) {
            var panel = new Canvas { Width = 760, Height = 918 };
            if (!left) panel.RenderTransform = new ScaleTransform { ScaleX = -1, CenterX = 380 };
            root.Children.Add(panel);
            var color = Solid(left ? cyan : coral);
            var shoulder = Path("M 81 216 Q 92 100 208 98 H 288 Q 310 98 310 124 L 304 176 Z", keyFill);
            AddKey(panel, left ? "L" : "R", shoulder, keyFill, "", 0, 0);
            panel.Children.Add(Path("M 282 168 H 316 Q 327 168 327 182 V 764 Q 327 778 316 778 H 282 Z", color));
            var face = Path("M 80 260 Q 80 130 213 130 H 292 Q 309 130 309 148 V 816 Q 309 834 291 834 H 216 Q 80 834 80 690 Z", shell);
            face.Stroke = Solid("171C20"); face.StrokeThickness = 4;
            panel.Children.Add(face);
            foreach (double at in new[] { 275, 583 }) {
                var rail = new Rectangle { Width = 14, Height = 90, RadiusX = 5, RadiusY = 5, Fill = Solid("23272A") };
                Canvas.SetLeft(rail, 317); Canvas.SetTop(rail, at); panel.Children.Add(rail);
            }
            Circle(panel, 317, 415, 7, Solid("1F2427"), null, 0);
            for (int i = 0; i < 4; i++) Circle(panel, 318, 464 + 16 * i, 4, Solid("171D21"), null, 0);
        }
        AddRearControl(root, "ZL", 196, 42, true, false);
        AddRearControl(root, "ZR", 564, 42, true, true);
        AddMenuKey(root, "−", 258, 192, false);
        AddMenuKey(root, "+", 502, 192, true);
        Circle(root, 194, 315, 81, Solid(cyan), null, 0);
        Circle(root, 566, 563, 81, Solid(coral), null, 0);
        leftRim = AddStick(root, 194, 315, 74, leftMovement);
        rightRim = AddStick(root, 566, 563, 74, rightMovement);
        AddRoundKey(root, "↑", 194, 486, 31, "▲", 23);
        AddRoundKey(root, "←", 132, 548, 31, "◀", 23);
        AddRoundKey(root, "↓", 194, 610, 31, "▼", 23);
        AddRoundKey(root, "→", 256, 548, 31, "▶", 23);
        AddRoundKey(root, "X", 566, 257, 31, "X");
        AddRoundKey(root, "A", 628, 319, 31, "A");
        AddRoundKey(root, "Y", 504, 319, 31, "Y");
        AddRoundKey(root, "B", 566, 381, 31, "B");
        AddSquareKey(root, "截图", 251, 696, 44, "○", 25);
        Circle(root, 509, 696, 31, Solid("97A0A4"), null, 0);
        AddRoundKey(root, "HOME", 509, 696, 25, "⌂", 29);
        AddSquareKey(root, "C", 509, 768, 44, "C", 25);
        Indicator(root, "LS", 194, 885); Indicator(root, "RS", 566, 885);
        Content = new Viewbox { Child = root, Stretch = Stretch.Uniform };
        AutomationProperties.SetName(this, "Joy-Con 2 左右合并预览，左右摇杆和按键分别高亮");
    }
}
