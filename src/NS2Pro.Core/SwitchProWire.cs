namespace NS2Pro.Core;

/// <summary>VIIPER ns2pro fixed-size stream. No VPCM header or battery trailer.</summary>
public static class SwitchProWire
{
    public const string DeviceType = "ns2pro";
    public const int InputSize = 24, FeedbackSize = 34;

    // Only the four calibrated, layout-independent axes are shared with XInput.
    // Nintendo buttons come directly from Decode, including the third byte.
    public static byte[] Input(uint buttons, XboxReport axes, MotionState? motion) =>
        RustCore.Output(RustCore.OutputKind.Nintendo, buttons, axes, motion);

    // LED-only updates must neither interrupt nor extend the current rumble lease.
    public static unsafe HapticFrame? Feedback(ReadOnlySpan<byte> data)
    {
        fixed (byte* ptr = data)
            return RustCore.ns2p_feedback(new(ptr, data.Length), out var frame) switch {
                1 => frame, 0 => null,
                _ => throw new InvalidDataException("VIIPER 的 Switch 2 Pro 反馈格式不兼容，请检查后端版本。")
            };
    }
}
