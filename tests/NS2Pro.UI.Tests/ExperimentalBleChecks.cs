using System.Runtime.InteropServices;
using NS2Pro.App.Services;
using Windows.Devices.Bluetooth;

internal static class ExperimentalBleChecks
{
    // Offline only. Read the projected ABI without obtaining a BluetoothLEDevice.
    internal static void Run()
    {
        using var first = ExperimentalBleParameters.Create();
        using var second = ExperimentalBleParameters.Create();
        CheckValues(first.Value);
        CheckMetadata(first.Value);
        first.Dispose();
        first.Dispose();
        try {
            _ = first.Value;
            throw new InvalidOperationException("Disposed BLE parameters are still accessible");
        } catch (ObjectDisposedException) { }
        GC.Collect();
        CheckValues(second.Value);
        CheckMetadata(second.Value);
    }

    private static void CheckValues(BluetoothLEPreferredConnectionParameters value)
    {
        if ((value.MinConnectionInterval, value.MaxConnectionInterval,
            value.ConnectionLatency, value.LinkTimeout) != (6, 6, 0, 200))
            throw new InvalidOperationException("Incorrect BLE interval, latency or supervision timeout");
    }

    private delegate int GetIids(nint self, out uint count, out nint ids);
    private delegate int GetClassName(nint self, out nint name);
    private delegate int GetTrustLevel(nint self, out int level);

    private static T Slot<T>(nint self, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), index * IntPtr.Size));

    private static void CheckMetadata(BluetoothLEPreferredConnectionParameters value)
    {
        var iid = new Guid("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");
        var native = ((WinRT.IWinRTObject)value).NativeObject;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native.ThisPtr, in iid, out var inspectable));
        try {
            Marshal.ThrowExceptionForHR(Slot<GetIids>(inspectable, 3)(inspectable, out var count, out var ids));
            try {
                if (count != 1 || ids == 0 || Marshal.PtrToStructure<Guid>(ids) != new Guid("F2F44344-7372-5F7B-9B34-29C944F5A715"))
                    throw new InvalidOperationException("Unexpected BLE parameter IID");
            } finally { Marshal.FreeCoTaskMem(ids); }
            Marshal.ThrowExceptionForHR(Slot<GetClassName>(inspectable, 4)(inspectable, out var name));
            try {
                if (WinRT.MarshalString.FromAbi(name) != "Windows.Devices.Bluetooth.BluetoothLEPreferredConnectionParameters")
                    throw new InvalidOperationException("Missing BLE parameter runtime metadata");
            } finally { WinRT.MarshalString.DisposeAbi(name); }
            Marshal.ThrowExceptionForHR(Slot<GetTrustLevel>(inspectable, 5)(inspectable, out var level));
            if (level != 0) throw new InvalidOperationException("BLE parameters require elevated trust");
        } finally {
            Marshal.Release(inspectable);
            GC.KeepAlive(native);
        }
    }
}
