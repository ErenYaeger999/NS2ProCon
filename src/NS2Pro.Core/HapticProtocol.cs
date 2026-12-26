using System.Runtime.InteropServices;

namespace NS2Pro.Core;

// Frequencies are Nintendo protocol codes, not a promise of measured actuator Hz.
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct HapticSample(double LowAmplitude, double HighAmplitude,
    ushort LowFrequency, ushort HighFrequency)
{
    public bool IsSilent => !(double.IsFinite(LowAmplitude) && LowAmplitude > 0) && !(double.IsFinite(HighAmplitude) && HighAmplitude > 0);
    internal HapticSample HighFirst => new(HighAmplitude, LowAmplitude, HighFrequency, LowFrequency);
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct HapticMotor(double LowAmplitude, double HighAmplitude,
    ushort LowFrequency = HapticProtocol.LowCarrierCode, ushort HighFrequency = HapticProtocol.HighCarrierCode)
{
    internal HapticSample First => new(LowAmplitude, HighAmplitude, LowFrequency, HighFrequency);
    internal HapticSample Second { get; init; }
    internal HapticSample Third { get; init; }
    internal uint ExtraSamples { get; init; }
    public int SampleCount => (int)ExtraSamples + 1;
    internal HapticMotor HighFirst => new(HighAmplitude, LowAmplitude, HighFrequency, LowFrequency) {
        ExtraSamples = ExtraSamples, Second = Second.HighFirst, Third = Third.HighFirst
    };
    public bool IsSilent => First.IsSilent && (ExtraSamples == 0 || Second.IsSilent) && (ExtraSamples < 2 || Third.IsSilent);
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct HapticFrame(HapticMotor Left, HapticMotor Right)
{
    public bool IsSilent => Left.IsSilent && Right.IsSilent;
    // SDL's Switch 2 reports place the high oscillator in bits 0..19.
    // Only synthesized PCM needs ordering. Native frames are already on-wire.
    internal HapticFrame PcmWireOrder => new(Left.HighFirst, Right.HighFirst);
    public static HapticFrame Silent => default;
}

public enum HapticTest { Low, High, Left, Right, Click, Pulses, DualSenseHd }

/// <summary>Switch 2 Pro BLE vibration, separate from USB HID output reports.</summary>
public static class HapticProtocol
{
    // A conservative software ceiling, not a manufacturer-certified continuous-output limit.
    public const int AmplitudeCeiling = 500;
    // SDL's corroborated compatibility controls. These are wire codes, not Hertz.
    public const ushort LowCarrierCode = 0x112, HighCarrierCode = 0x187;
    public const int PacketSize = 33;
    public static readonly Guid BluetoothUuid = new("cc483f51-9258-427d-a939-630c31f72b05");

    public static HapticFrame FromXbox(byte low, byte high)
    {
        RustCore.ns2p_xbox(low, high, out var frame);
        return frame;
    }

    public static HapticFrame TestFrame(HapticTest test, TimeSpan elapsed) => TestStep(test, elapsed).Frame;

    public static (HapticFrame Frame, TimeSpan UntilChange) TestStep(HapticTest test, TimeSpan elapsed)
    {
        if (test == HapticTest.DualSenseHd) return DualSenseDemo.Step(elapsed);
        long ticks = RustCore.ns2p_step(test, elapsed.Ticks, out var frame);
        return (frame, TimeSpan.FromTicks(ticks));
    }

    public static TimeSpan TestDuration(HapticTest test) => test == HapticTest.DualSenseHd
        ? DualSenseDemo.Duration : TimeSpan.FromTicks(RustCore.ns2p_duration(test));

    public static unsafe byte[] EncodeBluetooth(HapticFrame frame, byte sequence, double strength)
    {
        var packet = new byte[PacketSize];
        fixed (byte* dst = packet)
            if (RustCore.ns2p_rumble(in frame, sequence, strength, new(dst, packet.Length)) != packet.Length)
                throw new InvalidDataException("生成蓝牙震动报告失败");
        return packet;
    }

    internal static double FiniteUnit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
}
