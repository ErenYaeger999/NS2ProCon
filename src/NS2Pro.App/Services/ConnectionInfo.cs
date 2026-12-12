namespace NS2Pro.App.Services;

public enum ConnectionPhase { Idle, Preparing, Searching, Connecting, Connected, Stopping, Error, WaitingForInput }

public enum ConnectionRemedy { None, Bluetooth, Driver, Restart, Diagnostics, Enhancement }

public sealed record ConnectionInfo(ConnectionPhase Phase, string Message, string? Address = null, double Hertz = 0, long Reports = 0,
    ConnectionRemedy Remedy = ConnectionRemedy.None)
{
    internal GameOutputMode? Output { get; init; }
    internal bool HasLink => Phase is ConnectionPhase.Connected or ConnectionPhase.WaitingForInput;
    internal bool CanStop => HasLink || Phase is ConnectionPhase.Preparing or ConnectionPhase.Searching or ConnectionPhase.Connecting;
    internal bool IsActive => CanStop || Phase == ConnectionPhase.Stopping;
    internal bool CanStart => Phase is ConnectionPhase.Idle or ConnectionPhase.Error;
    internal string ActionText => HasLink ? "断开 PC 连接" : Phase switch {
        ConnectionPhase.Preparing or ConnectionPhase.Searching or ConnectionPhase.Connecting => "取消连接",
        ConnectionPhase.Stopping => "正在断开…",
        ConnectionPhase.Error when Remedy == ConnectionRemedy.Bluetooth => "打开蓝牙设置",
        ConnectionPhase.Error when Remedy == ConnectionRemedy.Driver => "安装通用驱动",
        ConnectionPhase.Error when Remedy == ConnectionRemedy.Restart => "重新检查",
        ConnectionPhase.Error when Remedy == ConnectionRemedy.Diagnostics => "查看诊断",
        ConnectionPhase.Error when Remedy == ConnectionRemedy.Enhancement => "检查增强模式",
        ConnectionPhase.Error => "重试连接",
        _ => "连接手柄"
    };
}

internal sealed record ConnectionPresentation(ConnectionInfo Info, GameOutputMode Requested,
    EnhancementStatus Enhancement, string? AudioWarning)
{
    internal GameOutputMode Mode => Info.Output ?? Requested;
    internal bool Enhanced => Mode == GameOutputMode.DualSenseExperimental;
    internal bool Connected => Info.Phase == ConnectionPhase.Connected;
    internal bool Fallback => Info.Output == GameOutputMode.Xbox && Requested != GameOutputMode.Xbox;
    internal string OutputLabel => Enhanced ? "DualSense · 实验增强" : "Xbox 360 · 通用兼容";
    internal string OutputTitle => Connected ? "本次输出" : Info.Phase switch {
        ConnectionPhase.WaitingForInput => "暂停输出",
        ConnectionPhase.Stopping => "正在释放",
        ConnectionPhase.Error => "输出未就绪",
        _ => "计划使用"
    };
    internal string PhaseLabel => Info.Phase switch {
        ConnectionPhase.Connected => "已连接", ConnectionPhase.WaitingForInput => "等待输入",
        ConnectionPhase.Searching => "等待 SYNC", ConnectionPhase.Connecting => "连接中",
        ConnectionPhase.Preparing => "正在准备", ConnectionPhase.Stopping => "正在断开",
        ConnectionPhase.Error => "连接未完成", _ => "未连接"
    };

    internal string EnhancementMessage(bool receiving) => Info.Phase switch {
        ConnectionPhase.Connected when Enhanced => AudioWarning ??
            (receiving ? "正在接收游戏原生触觉" : "增强模式已连接，等待游戏反馈"),
        ConnectionPhase.WaitingForInput => "输入已暂停，正在等待新数据。",
        ConnectionPhase.Stopping => "正在断开并释放虚拟手柄…",
        _ when Fallback => FallbackMessage,
        ConnectionPhase.Searching or ConnectionPhase.Connecting or ConnectionPhase.Preparing => PhaseLabel + " · " + OutputLabel,
        _ => Enhancement.Message
    };

    internal const string FallbackMessage = "增强暂未就绪，本次使用通用兼容。已保留增强偏好，可在设置中重新检测。";
}
