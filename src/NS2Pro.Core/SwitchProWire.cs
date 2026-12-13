using System.Buffers.Binary;

namespace NS2Pro.Core;

/// <summary>VIIPER ns2pro fixed-size stream. No VPCM header or battery trailer.</summary>
public static class SwitchProWire
{
    public const string DeviceType = "ns2pro";
    public const int InputSize = 24, FeedbackSize = 34;

    // Only the four calibrated, layout-independent axes are shared with XInput.
    // Nintendo buttons come directly from Decode, including the third byte.
    public static byte[] Input(uint buttons, XboxReport axes, MotionState? motion)
    {
        var packet = new byte[InputSize];
        BinaryPrimitives.WriteUInt32LittleEndian(packet, buttons & 0x1fffff);
        WriteAxis(4, axes.LeftX);
        WriteAxis(6, axes.LeftY);
        WriteAxis(8, axes.RightX);
        WriteAxis(10, axes.RightY);
        // Invert the physical FD2 -> Y-up transform, retaining gyro bias correction.
        WriteVector(12, motion?.Acceleration ?? new(0, 1, 0), MotionProtocol.AccelScale);
        WriteVector(18, motion?.Gyroscope ?? default, MotionProtocol.GyroScale);
        return packet;

        void WriteAxis(int offset, short value) => BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(offset),
            (ushort)Math.Clamp(2048 + Math.Round(value * (value < 0 ? 2048d : 2047d) / 32767), 0, 4095));

        void WriteVector(int offset, MotionVector value, double scale)
        {
            if (!value.IsFinite) return;
            Write(offset, value.X);
            Write(offset + 2, -value.Z);
            Write(offset + 4, value.Y);
            void Write(int index, double component) => BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(index),
                (short)Math.Clamp(Math.Round(component / scale), short.MinValue, short.MaxValue));
        }
    }

    // LED-only updates must neither interrupt nor extend the current rumble lease.
    public static HapticFrame? Feedback(ReadOnlySpan<byte> data)
    {
        if (data.Length != FeedbackSize || (data[32] & ~3) != 0)
            throw new InvalidDataException("VIIPER 的 Switch 2 Pro 反馈格式不兼容，请检查后端版本。");
        return (data[32] & 1) == 0 ? null : new HapticFrame(Motor(data), Motor(data[16..]));
    }

    private static HapticMotor Motor(ReadOnlySpan<byte> data)
    {
        // USB HD Rumble 2 has one to three 5 ms samples per hand. Only decode
        // enabled motor blocks, never forward USB commands or their sequence.
        int header = data[0] >> 4;
        if (header is < 5 or > 7) return default;
        var first = Sample(data[1..6]);
        return new(first.LowAmplitude, first.HighAmplitude, first.LowFrequency, first.HighFrequency) {
            Second = header >= 6 ? Sample(data[6..11]) : null,
            Third = header == 7 ? Sample(data[11..16]) : null
        };
    }

    private static HapticSample Sample(ReadOnlySpan<byte> data)
    {
        ulong packed = BinaryPrimitives.ReadUInt32LittleEndian(data) | ((ulong)data[4] << 32);
        static double Gain(ulong code) => Math.Min(1, (code & 1023) / (double)HapticProtocol.AmplitudeCeiling);
        return new(Gain(packed >> 10), Gain(packed >> 30), (ushort)(packed & 1023), (ushort)((packed >> 20) & 1023));
    }
}
