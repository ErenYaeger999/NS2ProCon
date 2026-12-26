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
        ConnectionPhase.Error when Remedy == ConnectionRemedy.Driver => "安装 Xbox 驱动",
        ConnectionPhase.Error when Remedy == ConnectionRemedy.Restart => "重新检查",
        ConnectionPhase.Error when Remedy == ConnectionRemedy.Diagnostics => "查看诊断",
        ConnectionPhase.Error when Remedy == ConnectionRemedy.Enhancement => "检查输出组件",
        ConnectionPhase.Error => "重试连接",
        _ => "连接手柄"
    };
}

internal sealed record ConnectionPresentation(ConnectionInfo Info, GameOutputMode Requested,
    EnhancementStatus Enhancement, string? AudioWarning)
{
    internal GameOutputMode Mode => Info.Output ?? Requested;
    internal bool PlayStation => Mode == GameOutputMode.DualSenseExperimental;
    internal bool Nintendo => Mode == GameOutputMode.Switch2Pro;
    internal bool UsesBackend => Mode != GameOutputMode.Xbox;
    internal bool Connected => Info.Phase == ConnectionPhase.Connected;
    internal bool Fallback => Info.Output == GameOutputMode.Xbox && Requested == GameOutputMode.DualSenseExperimental;
    internal string OutputLabel => Mode.Name();
    internal string OutputTitle => Connected ? "本次输出" : Info.Phase switch {
        ConnectionPhase.WaitingForInput => "暂停输出",
        ConnectionPhase.Stopping => "正在释放",
        ConnectionPhase.Error when Info.Remedy is ConnectionRemedy.Driver or ConnectionRemedy.Restart or ConnectionRemedy.Enhancement => "输出未就绪",
        _ => "计划使用"
    };
    // A preference is not the device currently visible to a game. In particular,
    // DualSense can fall back to Xbox without changing the user's next connection.
    internal string OutputSummary => $"{OutputTitle} · {OutputLabel}";
    internal bool CanTryBackend => UsesBackend && (Enhancement.Ready || Enhancement.Phase is EnhancementPhase.Unchecked or EnhancementPhase.Cancelled);
    internal bool FallbackBlocked => PlayStation && Info.Remedy is ConnectionRemedy.Driver or ConnectionRemedy.Restart;
    internal bool NeedsXboxDriver => Mode == GameOutputMode.Xbox || FallbackBlocked ||
        PlayStation && !CanTryBackend && !Enhancement.Busy;
    internal bool NeedsBackendHelp => Info.CanStart && Requested != GameOutputMode.Xbox &&
        (Info.Remedy == ConnectionRemedy.Enhancement || FallbackBlocked ||
            Info.Remedy == ConnectionRemedy.None && !CanTryBackend && !Enhancement.Busy);
    internal bool NeedsRecheck => NeedsBackendHelp && Enhancement.Ready;
    internal string BackendSummary => NeedsRecheck ? "上次连接未能验证手柄，请重新检测。" : Enhancement.Message;
    internal bool RequiresSetup => FallbackBlocked || Nintendo && NeedsBackendHelp;
    internal string PrimaryAction => FallbackBlocked ? "检查 DualSense" : RequiresSetup ? "检查输出组件" : Info.ActionText;
    internal string PhaseLabel => Info.Phase switch {
        ConnectionPhase.Connected => "已连接", ConnectionPhase.WaitingForInput => "等待输入",
        ConnectionPhase.Searching => "等待 SYNC", ConnectionPhase.Connecting => "连接中",
        ConnectionPhase.Preparing => "正在准备", ConnectionPhase.Stopping => "正在断开",
        ConnectionPhase.Error => "连接未完成", _ => "未连接"
    };

    internal string OutputHint => Requested switch {
        GameOutputMode.Switch2Pro => "保留任天堂原生键位。六轴和 HD 震动需要游戏或模拟器支持二代 Pro。",
        GameOutputMode.DualSenseExperimental => "支持六轴，可将 PS 原生触觉转为 HD 震动。连接时会创建虚拟音频设备，游戏可能显示 PS 图标。",
        _ => "适合大多数 PC 游戏，支持 XInput 和普通震动。在「按键映射」选 Nintendo 布局，按 A 就会输出 A。"
    };

    internal string EnhancementMessage(bool receiving) => Info.Phase switch {
        ConnectionPhase.Connected when Nintendo =>
            receiving ? "正在接收 Nintendo HD 震动" : "Switch 2 Pro 已连接，等待游戏发送震动",
        ConnectionPhase.Connected when PlayStation => AudioWarning ??
            (receiving ? "正在将 PS 原生触觉转为 HD 震动" : "DualSense 已连接，等待游戏反馈"),
        ConnectionPhase.WaitingForInput => "输入已暂停，正在等待新数据。",
        ConnectionPhase.Stopping => "正在断开并释放虚拟手柄…",
        _ when Fallback => FallbackMessage,
        ConnectionPhase.Searching or ConnectionPhase.Connecting or ConnectionPhase.Preparing => PhaseLabel + " · " + OutputLabel,
        _ => BackendSummary
    };

    internal const string FallbackMessage = "DualSense 未就绪，本次使用 Xbox 360，六轴和 PS 触觉不可用。下次仍优先连接 DualSense。";
}
