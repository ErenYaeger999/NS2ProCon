using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;

namespace NS2Pro.App.Services;

/// <summary>Owns a single experimental preference and its WinRT projection.
/// Keep this owner until the corresponding connection request has been released.</summary>
internal sealed class ExperimentalBleParameters : IDisposable
{
    private sealed record Projection(BleParameterValue Source, BluetoothLEPreferredConnectionParameters Value);
    private Projection? projection;

    private ExperimentalBleParameters(Projection projection) => this.projection = projection;

    public BluetoothLEPreferredConnectionParameters Value =>
        Volatile.Read(ref projection)?.Value ?? throw new ObjectDisposedException(nameof(ExperimentalBleParameters));

    public static ExperimentalBleParameters Create()
    {
        var source = new BleParameterValue();
        var pointer = Marshal.GetComInterfaceForObject(source, typeof(IBlePreferredParameters));
        try {
            var value = BluetoothLEPreferredConnectionParameters.FromAbi(pointer);
            if (value is null || (value.MinConnectionInterval, value.MaxConnectionInterval,
                value.ConnectionLatency, value.LinkTimeout) != (6, 6, 0, 200))
                throw new InvalidOperationException("无法读回 7.5 ms 蓝牙连接参数");
            return new(new Projection(source, value));
        } finally {
            // FromAbi holds its own reference. Only release the one obtained above.
            Marshal.Release(pointer);
        }
    }

    public void Dispose() => Interlocked.Exchange(ref projection, null);
}

// Public types for the CLR COM callable wrapper. Expose IInspectable separately
// for QueryInterface and repeat its three slots on the flattened WinRT interface.
[ComVisible(true), Guid("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IBleInspectable
{
    [PreserveSig] int GetIids(out uint count, out nint ids);
    [PreserveSig] int GetRuntimeClassName(out nint name);
    [PreserveSig] int GetTrustLevel(out int level);
}

// Windows.Devices.Bluetooth.IBluetoothLEPreferredConnectionParameters, in ABI order.
[ComVisible(true), Guid("F2F44344-7372-5F7B-9B34-29C944F5A715"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IBlePreferredParameters
{
    [PreserveSig] int GetIids(out uint count, out nint ids);
    [PreserveSig] int GetRuntimeClassName(out nint name);
    [PreserveSig] int GetTrustLevel(out int level);
    [PreserveSig] int GetLinkTimeout(out ushort value);
    [PreserveSig] int GetConnectionLatency(out ushort value);
    [PreserveSig] int GetMinConnectionInterval(out ushort value);
    [PreserveSig] int GetMaxConnectionInterval(out ushort value);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class BleParameterValue : IBleInspectable, IBlePreferredParameters
{
    internal BleParameterValue() { }

    public int GetIids(out uint count, out nint ids)
    {
        // The caller owns the array. IUnknown and IInspectable are implicit.
        count = 0;
        ids = 0;
        try {
            ids = Marshal.AllocCoTaskMem(Marshal.SizeOf<Guid>());
            Marshal.StructureToPtr(typeof(IBlePreferredParameters).GUID, ids, false);
            count = 1;
            return 0;
        } catch (Exception error) {
            Marshal.FreeCoTaskMem(ids);
            ids = 0;
            return error.HResult;
        }
    }

    public int GetRuntimeClassName(out nint name)
    {
        try {
            name = WinRT.MarshalString.FromManaged(typeof(BluetoothLEPreferredConnectionParameters).FullName!);
            return 0;
        } catch (Exception error) {
            name = 0;
            return error.HResult;
        }
    }

    public int GetTrustLevel(out int level) { level = 0; return 0; }

    // Timeout units are 10 ms (2 seconds); interval units are 1.25 ms (7.5 ms).
    public int GetLinkTimeout(out ushort value) { value = 200; return 0; }
    public int GetConnectionLatency(out ushort value) { value = 0; return 0; }
    public int GetMinConnectionInterval(out ushort value) { value = 6; return 0; }
    public int GetMaxConnectionInterval(out ushort value) { value = 6; return 0; }
}
