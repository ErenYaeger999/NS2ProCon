using NS2Pro.Core;

namespace NS2Pro.App.Services;

internal static class ControllerGrips
{
    internal static bool Accepts(this ControllerGrip grip, ControllerModel model) => grip switch {
        ControllerGrip.Pro => model == ControllerModel.Pro,
        ControllerGrip.JoyPair => model is ControllerModel.JoyLeft or ControllerModel.JoyRight,
        _ => false
    };

    internal static string Name(this ControllerGrip grip) => grip switch {
        ControllerGrip.JoyPair => "Joy-Con 2 · 左右合并",
        _ => "Switch 2 Pro Controller"
    };

    internal static string SyncInstructions(this ControllerGrip grip) => grip switch {
        ControllerGrip.JoyPair => "长按两只手柄侧边的 SYNC 键，让两边指示灯同时滚动。",
        _ => "再长按充电口旁的 SYNC 键，直到指示灯循环闪烁。"
    };
}
