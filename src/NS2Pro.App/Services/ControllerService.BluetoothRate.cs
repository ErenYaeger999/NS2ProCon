using NS2Pro.Core;
using Windows.Devices.Bluetooth;
using Windows.Foundation.Metadata;

namespace NS2Pro.App.Services;

public sealed partial class ControllerService
{
    private volatile ConnectionPreference? connectionPreference;
    private bool highRateInterrupted;
    internal string HighRateStatus => connectionPreference?.Status ?? "";
    internal static bool HighRateSupported { get; } = SupportsRateControl();

    private static bool SupportsRateControl()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return false;
        try {
            const string type = "Windows.Devices.Bluetooth.BluetoothLEDevice";
            return ApiInformation.IsMethodPresent(type, "RequestPreferredConnectionParameters") &&
                   ApiInformation.IsMethodPresent(type, "GetConnectionParameters");
        } catch (Exception) { return false; }
    }

    private ConnectionPreference OpenPreference(BluetoothLEDevice device, CancellationToken token, ControllerGrip grip) =>
        new(settings.HighReportRate && grip != ControllerGrip.JoyPair, HighRateSupported, highRateInterrupted,
            fast => HighRateSupported ? RequestInterval(device, fast) : null,
            () => device.GetConnectionParameters().ConnectionInterval, token,
            message => AppLog.Write("info", "蓝牙回报率 · " + message));

    private static IDisposable? RequestInterval(BluetoothLEDevice device, bool fast)
    {
        ExperimentalBleParameters? custom = fast ? ExperimentalBleParameters.Create() : null;
        BluetoothLEPreferredConnectionParametersRequest? request = null;
        try {
            request = device.RequestPreferredConnectionParameters(custom?.Value ??
                BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
            var result = request.Status;
            AppLog.Write("info", $"蓝牙参数请求 · {(fast ? "实验 7.5 ms" : "吞吐优先")} · {result}");
            if (result != BluetoothLEPreferredConnectionParametersRequestStatus.Success) return null;
            var lease = new ParameterLease(request, custom);
            request = null;
            custom = null;
            return lease;
        } finally {
            try { request?.Dispose(); }
            finally { custom?.Dispose(); }
        }
    }

    // Keep the projected object and its backing implementation alive until the OS
    // has released the corresponding request, including during cancellation.
    private sealed class ParameterLease(IDisposable request, ExperimentalBleParameters? custom) : IDisposable
    {
        public void Dispose()
        {
            try { request.Dispose(); }
            finally { custom?.Dispose(); }
        }
    }
}
