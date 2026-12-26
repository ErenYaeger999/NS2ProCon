using System.Buffers.Binary;

namespace NS2Pro.Core;

public readonly record struct DualSenseTouch(ushort X, ushort Y, byte TrackingId, bool Active, bool Clicked);

/// <summary>Public VIIPER V5 wire format; implemented locally without linking backend libraries.</summary>
public static class DualSenseWire
{
    public const string DeviceType = "dualsensecombinedaudioduplexv5";
    public const int HeaderSize = 16, FeedbackSize = 474;

    public static byte[] Encode(byte type, uint sequence, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > 4096) throw new ArgumentException("触觉帧过大");
        var result = new byte[HeaderSize + payload.Length];
        "VPCM"u8.CopyTo(result); result[4] = 5; result[5] = type;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6), (ushort)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), sequence);
        payload.CopyTo(result.AsSpan(HeaderSize));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), Crc(result.AsSpan(4, 8), payload));
        return result;
    }

    public static int PayloadLength(ReadOnlySpan<byte> header)
    {
        if (header.Length != HeaderSize || !header[..4].SequenceEqual("VPCM"u8) || header[4] != 5)
            throw new InvalidDataException("触觉后端不是兼容的 VPCM V5 协议");
        int size = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
        if (size > 4096) throw new InvalidDataException("触觉后端帧长度无效");
        return size;
    }

    public static byte Validate(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, ref uint? previous)
    {
        if (PayloadLength(header) != payload.Length || BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) != Crc(header.Slice(4, 8), payload))
            throw new InvalidDataException("触觉后端帧校验失败");
        uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        if (previous.HasValue && sequence != unchecked(previous.Value + 1)) throw new InvalidDataException("触觉后端帧序号中断");
        previous = sequence;
        return header[5];
    }

    public static byte[] Input(XboxReport report, MotionState? motion = null, DualSenseTouch touch = default)
    {
        var payload = RustCore.Output(RustCore.OutputKind.DualSense, 0, report, motion);
        if (touch.Clicked) payload[6] |= 0x02; // ButtonTouchpad = 0x00020000
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(11), touch.X);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(13), touch.Y);
        // V5 uses bit 7 for finger UP. A zero-filled slot is a live touch at (0, 0).
        payload[15] = (byte)((touch.TrackingId & 0x7f) | (touch.Active ? 0 : 0x80));
        payload[20] = 0x80;
        return payload;
    }

    private static uint Crc(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in header) crc = Byte(crc, value);
        foreach (byte value in payload) crc = Byte(crc, value);
        return ~crc;
        static uint Byte(uint crc, byte value) {
            crc ^= value;
            for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            return crc;
        }
    }
}

/// <summary>Experimental stereo PCM-to-parametric-LRA approximation, not lossless HD Rumble 2.</summary>
public sealed class DualSenseHaptics
{
    private readonly byte[] previous = new byte[64];

    public unsafe HapticFrame Process(ReadOnlySpan<byte> pcm)
    {
        fixed (byte* old = previous, current = pcm) {
            if (RustCore.ns2p_pcm(new(old, previous.Length), new(current, pcm.Length), out var frame) == 0)
                throw new InvalidDataException("原生触觉采样长度应为 64 字节");
            pcm.CopyTo(previous);
            return frame;
        }
    }

    public void Reset() => Array.Clear(previous);
}
