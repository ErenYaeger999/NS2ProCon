namespace NS2Pro.Core;

public readonly record struct ControllerIdentity(string Id, Guid Container, string? InstanceId);
public readonly record struct DeviceNode(string? Parent, string? Service);

/// <summary>Audio protection is optional. New HID interfaces alone are insufficient
/// evidence that an endpoint belongs to the virtual device.</summary>
public static class AudioProtection
{
    public static async Task<string?> StartupIssueAsync(Task initialization, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try {
            await initialization.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return null;
        } catch (Exception error) {
            token.ThrowIfCancellationRequested();
            return error is OperationCanceledException or TimeoutException ?
                "音频设备检查超时，请在 Windows 声音设置中确认扬声器和麦克风。" :
                "未能记住音频设备，可在声音设置中手动选择：" + error.Message;
        }
    }

    public static Guid ConfirmContainer(Guid candidate, Guid confirmed) =>
        candidate != Guid.Empty && candidate == confirmed ? candidate :
        throw new IOException("虚拟手柄在音频检测期间发生变化，已停止自动保持音频设备。");

    public static async Task<Guid> FindVirtualContainerAsync(IReadOnlyList<ControllerIdentity> before,
        IReadOnlyList<ControllerIdentity> current, Func<string, CancellationToken, Task<DeviceNode>> readNode,
        CancellationToken token)
    {
        Guid selected = Guid.Empty;
        foreach (var candidate in current) {
            if (candidate.Container == Guid.Empty || before.Any(previous =>
                previous.Id.Equals(candidate.Id, StringComparison.OrdinalIgnoreCase) || previous.Container == candidate.Container)) continue;
            // The pinned USBIP driver registers the usbip2_ude service on its emulated host.
            // A physical DualSense can share its VID/PID but not this parent chain.
            string? instance = candidate.InstanceId;
            for (int depth = 0; depth < 10 && !string.IsNullOrWhiteSpace(instance); depth++) {
                token.ThrowIfCancellationRequested();
                var node = await readNode(instance, token).ConfigureAwait(false);
                if (string.Equals(node.Service, "usbip2_ude", StringComparison.OrdinalIgnoreCase)) {
                    if (selected != Guid.Empty && selected != candidate.Container)
                        throw new IOException("检测到多个新增虚拟 DualSense，无法确认本次音频设备。");
                    selected = candidate.Container;
                    break;
                }
                instance = node.Parent;
            }
        }
        return selected;
    }
}
