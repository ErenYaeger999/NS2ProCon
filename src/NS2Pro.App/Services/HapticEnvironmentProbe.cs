using System.Diagnostics;
using NS2Pro.Core;
using Windows.Devices.Enumeration;
using Windows.Devices.HumanInterfaceDevice;
using Windows.Media.Devices;

namespace NS2Pro.App.Services;

/// <summary>Verify the new USBIP controller. Only DualSense has an audio endpoint.</summary>
public static class HapticEnvironmentProbe
{
    private const string Container = "System.Devices.ContainerId";
    public static async Task VerifyAsync(int port, CancellationToken token)
    {
        await using var test = await OpenVerifiedAsync(port, token);
    }

    internal static async Task<GameOutputSession> OpenNintendoAsync(int port, CancellationToken caller)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        var before = await VirtualPadDiscovery.CaptureAsync(token, nintendo: true);
        var device = await ViiperGamepad.CreateAsync(port, token, nintendo: true);
        async Task<bool> ReadyAsync()
        {
            var container = await VirtualPadDiscovery.FindNewAsync(before, token, nintendo: true);
            return container != Guid.Empty && await VirtualPadDiscovery.HasNintendoControlAsync(container, token);
        }
        return await ValidateAttachedAsync(new(GameOutputMode.Switch2Pro, device), ReadyAsync,
            () => Task.CompletedTask, token, caller);
    }

    internal static async Task<GameOutputSession> OpenVerifiedAsync(int port, CancellationToken caller)
    {
        var started = Stopwatch.GetTimestamp();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        var audio = await EnhancedAudioGuard.StartAsync(token);
        ControllerIdentity[] before;
        GameOutputSession session;
        try {
            before = audio?.Before ?? await VirtualPadDiscovery.CaptureAsync(token);
            token.ThrowIfCancellationRequested();
            var device = await ViiperGamepad.CreateAsync(port, token, () => audio?.ControllerCreated());
            session = new(GameOutputMode.DualSenseExperimental, device, audio);
        } catch {
            if (audio is not null) await audio.DisposeAsync();
            throw;
        }

        var clock = Stopwatch.StartNew();
        async Task<bool> HasRendererAsync()
        {
            // The guard already checked the new HID, USBIP ancestry and audio container.
            // A failed or slow optional guard must not prevent independent validation.
            if (audio is not null) {
                if (audio.OwnedEndpoints.Any(e => e.Active && e.Flow == AudioFlow.Render && e.Container != Guid.Empty))
                    return true;
                if (audio.Warning is null && clock.Elapsed < TimeSpan.FromSeconds(1)) return false;
            }
            var container = await VirtualPadDiscovery.FindNewAsync(before, token);
            if (container == Guid.Empty) return false;
            var renderers = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector(), new[] { Container }).AsTask(token);
            return renderers.Any(d => d.Properties.TryGetValue(Container, out var id) &&
                Guid.TryParse(id?.ToString(), out var value) && value == container);
        }
        async Task WaitForAudioAsync()
        {
            var remaining = TimeSpan.FromSeconds(20) - Stopwatch.GetElapsedTime(started);
            if (audio is not null && remaining > TimeSpan.Zero)
                await audio.WaitForProtectionAsync(caller, remaining);
        }
        return await ValidateAttachedAsync(session, HasRendererAsync, WaitForAudioAsync, token, caller);
    }

    internal static async Task<GameOutputSession> ValidateAttachedAsync(GameOutputSession session, Func<Task<bool>> isReady,
        Func<Task> waitForAudio, CancellationToken deadline, CancellationToken caller)
    {
        try {
            var device = session.Output;
            var clock = Stopwatch.StartNew();
            deadline.ThrowIfCancellationRequested();
            device.Reset();
            while (clock.Elapsed < TimeSpan.FromSeconds(15)) {
                deadline.ThrowIfCancellationRequested();
                if (!device.FeedbackAvailable) throw new IOException("VIIPER 后端连接中断，请重新检测。");
                if (await isReady()) {
                    deadline.ThrowIfCancellationRequested();
                    // Only optional audio protection remains. A spent time budget here
                    // must not turn an already verified renderer into a failed output.
                    await waitForAudio();
                    caller.ThrowIfCancellationRequested();
                    if (!device.FeedbackAvailable) throw new IOException("验证期间 VIIPER 后端已断开，请重新检测。");
                    return session;
                }
                await Task.Delay(100, deadline);
            }
            if (session.Mode == GameOutputMode.Switch2Pro)
                throw new IOException("虚拟 Switch 2 Pro 的 HID 或 WinUSB 接口未就绪。请检查 VIIPER 是否支持 ns2pro 及 USBIP 驱动状态。");
            throw new IOException("Windows 尚未准备好虚拟手柄的触觉音频通道。若刚安装驱动，请先重启；否则稍后重新检测。");
        } catch {
            await session.DisposeAsync();
            throw;
        }
    }
}

internal static class VirtualPadDiscovery
{
    private const string Container = "System.Devices.ContainerId";
    internal static async Task<ControllerIdentity[]> CaptureAsync(CancellationToken token, bool nintendo = false)
    {
        const string instance = "System.Devices.DeviceInstanceId";
        var selector = nintendo ? HidDevice.GetDeviceSelector(1, 5, ControllerProtocol.VendorId, ControllerProtocol.ProductId)
            : HidDevice.GetDeviceSelector(1, 5, 0x054c, 0x0ce6);
        var devices = await DeviceInformation.FindAllAsync(selector,
            new[] { Container, instance }).AsTask(token);
        return devices.Select(device => new ControllerIdentity(device.Id,
            device.Properties.TryGetValue(Container, out var id) && Guid.TryParse(id?.ToString(), out var value) ? value : Guid.Empty,
            device.Properties.TryGetValue(instance, out var node) ? node as string : null)).ToArray();
    }

    internal static async Task<Guid> FindNewAsync(ControllerIdentity[] before, CancellationToken token, bool nintendo = false) =>
        await AudioProtection.FindVirtualContainerAsync(before, await CaptureAsync(token, nintendo), ReadNodeAsync, token);

    // Pinned VIIPER device/ns2pro/descriptor.go exposes a separate WinUSB interface
    // for report selection and streaming. A HID alone can enumerate yet stay idle.
    internal static async Task<bool> HasNintendoControlAsync(Guid container, CancellationToken token)
    {
        const string selector = "System.Devices.InterfaceClassGuid:=\"{7D8F1E5C-9D89-4E0D-A2F0-6D10F1F89A8F}\"";
        var devices = await DeviceInformation.FindAllAsync(selector, new[] { Container }).AsTask(token);
        return devices.Any(device => device.IsEnabled && device.Properties.TryGetValue(Container, out var id) &&
            Guid.TryParse(id?.ToString(), out var value) && value == container);
    }

    private static async Task<DeviceNode> ReadNodeAsync(string instance, CancellationToken token)
    {
        // Windows SDK devpkey.h, DEVPKEY_Device_Parent and DEVPKEY_Device_Service.
        const string parent = "{4340A6C5-93FA-4706-972C-7B648008A5A7} 8";
        const string service = "{A45C254E-DF1C-4EFD-8020-67D146A850E0} 6";
        var device = await DeviceInformation.CreateFromIdAsync(instance,
            new[] { parent, service }, DeviceInformationKind.Device).AsTask(token);
        if (device is null) return default;
        return new(device.Properties.TryGetValue(parent, out var id) ? id as string : null,
            device.Properties.TryGetValue(service, out var name) ? name as string : null);
    }
}
