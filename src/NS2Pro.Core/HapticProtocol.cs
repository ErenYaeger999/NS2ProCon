namespace NS2Pro.Core;

// Frequencies are Nintendo protocol codes, not a promise of measured actuator Hz.
internal readonly record struct HapticSample(double LowAmplitude, double HighAmplitude,
    ushort LowFrequency, ushort HighFrequency)
{
    public bool IsSilent => !(double.IsFinite(LowAmplitude) && LowAmplitude > 0) && !(double.IsFinite(HighAmplitude) && HighAmplitude > 0);
}

public readonly record struct HapticMotor(double LowAmplitude, double HighAmplitude,
    ushort LowFrequency = HapticProtocol.LowCarrierCode, ushort HighFrequency = HapticProtocol.HighCarrierCode)
{
    internal HapticSample First => new(LowAmplitude, HighAmplitude, LowFrequency, HighFrequency);
    internal HapticSample? Second { get; init; }
    internal HapticSample? Third { get; init; }
    internal int SampleCount => Third.HasValue ? 3 : Second.HasValue ? 2 : 1;
    public bool IsSilent => First.IsSilent && Second is not { IsSilent: false } && Third is not { IsSilent: false };
}

public readonly record struct HapticFrame(HapticMotor Left, HapticMotor Right)
{
    public bool IsSilent => Left.IsSilent && Right.IsSilent;
    public static HapticFrame Silent => default;
}

public enum HapticTest { Low, High, Left, Right, Click, Pulses }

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
        // XInput describes two frequency bands, not independent spatial L/R effects.
        // Keep both bands on both LRAs; preserve zero exactly and lift weak feedback modestly.
        var motor = new HapticMotor(Math.Pow(low / 255d, .9), Math.Pow(high / 255d, .9));
        return new(motor, motor);
    }

    public static HapticFrame TestFrame(HapticTest test, TimeSpan elapsed) => TestStep(test, elapsed).Frame;

    // Use exact tick boundaries for both playback and the writer's next wake-up.
    public static (HapticFrame Frame, TimeSpan UntilChange) TestStep(HapticTest test, TimeSpan elapsed)
    {
        var end = TestDuration(test);
        if (elapsed >= end) return default;
        long cycle = test == HapticTest.Pulses ? elapsed.Ticks / TimeSpan.FromMilliseconds(300).Ticks : 0;
        var off = TimeSpan.FromMilliseconds(test switch {
            HapticTest.Click => 60, HapticTest.Pulses => cycle * 300 + 70, _ => 650 });
        if (cycle >= 3 || elapsed >= off) {
            var next = test == HapticTest.Pulses && cycle < 2 ? TimeSpan.FromMilliseconds((cycle + 1) * 300) : end;
            return (default, next - elapsed);
        }
        var low = new HapticMotor(.55, 0);
        var high = new HapticMotor(0, .55);
        var mixed = new HapticMotor(.35, .35);
        HapticFrame frame = test switch { HapticTest.Low => new(low, low), HapticTest.High => new(high, high),
            HapticTest.Left => new(mixed, default), HapticTest.Right => new(default, mixed),
            _ => new(mixed, mixed) };
        return (frame, off - elapsed);
    }

    public static TimeSpan TestDuration(HapticTest test) => TimeSpan.FromSeconds(test switch {
        HapticTest.Click => .12, HapticTest.Pulses => 1, _ => .75 });

    public static byte[] EncodeBluetooth(HapticFrame frame, byte sequence, double strength)
    {
        var packet = new byte[PacketSize];
        WriteMotor(packet.AsSpan(1, 16), frame.Left, sequence, strength);
        WriteMotor(packet.AsSpan(17, 16), frame.Right, sequence, strength);
        return packet;
    }

    private static void WriteMotor(Span<byte> output, HapticMotor motor, byte sequence, double strength)
    {
        // Each side has its own count. BLE owns the sequence and unused slots stay zero.
        output[0] = (byte)(0x40 | (motor.SampleCount << 4) | (sequence & 15));
        WriteSample(output[1..6], motor.First, strength);
        if (motor.Second is { } second) WriteSample(output[6..11], second, strength);
        if (motor.Third is { } third) WriteSample(output[11..16], third, strength);
    }

    private static void WriteSample(Span<byte> output, HapticSample sample, double strength)
    {
        ulong value = (ulong)(uint)Math.Clamp((int)sample.LowFrequency, 0, 511) |
            ((ulong)Amplitude(sample.LowAmplitude, strength) << 10) |
            ((ulong)(uint)Math.Clamp((int)sample.HighFrequency, 0, 511) << 20) |
            ((ulong)Amplitude(sample.HighAmplitude, strength) << 30);
        for (int i = 0; i < 5; i++) output[i] = (byte)(value >> (8 * i));
    }

    private static int Amplitude(double amplitude, double strength) =>
        (int)Math.Round(FiniteUnit(amplitude) * FiniteUnit(strength) * AmplitudeCeiling);
    internal static double FiniteUnit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
}
