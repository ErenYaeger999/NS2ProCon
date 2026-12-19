using System.Diagnostics;

namespace NS2Pro.Core;

public enum ControllerModel : uint { Unknown, Pro = 0x2069, JoyLeft = 0x2067, JoyRight = 0x2066 }
public enum ControllerGrip : uint { Pro, JoyPair }

/// <summary>One physical set, serialized by the input pump. No native handles or retained byte buffers.</summary>
public sealed unsafe class JoyConSession
{
    private RustCore.JoySet state;
    private readonly StickCalibration left, right;
    public byte PrimaryReport { get; } = RustCore.ns2p_report(ControllerGrip.JoyPair);
    public int? LeftBattery => state.Left.Battery;
    public int? RightBattery => state.Right.Battery;
    public bool PowerKnown => LeftBattery.HasValue && RightBattery.HasValue;

    public JoyConSession(StickCalibration left, StickCalibration right)
    {
        this.left = left;
        this.right = right;
    }

    public bool Ready(long now) => RustCore.ns2p_joy_ready(in state, now, Stopwatch.Frequency) != 0;
    public void Reset() => RustCore.ns2p_joy_reset(ref state);

    public ControllerInput? Submit(byte report, ReadOnlySpan<byte> data, long at, ButtonLayout layout, double deadzone)
    {
        var config = new RustCore.Config(left, right, deadzone, layout, RearButtonTarget.None, RearButtonTarget.None);
        fixed (byte* ptr = data)
            return RustCore.ns2p_joy_submit(ref state, report, new(ptr, data.Length), at,
                Stopwatch.Frequency, in config, out var input) == 0 ? null : ControllerProtocol.ToInput(input);
    }

    public static byte[] Rumble(ReadOnlySpan<byte> packet, bool left)
    {
        var result = new byte[17];
        fixed (byte* src = packet, dst = result)
            if (RustCore.ns2p_joy_rumble(new(src, packet.Length), left ? 1u : 0, new(dst, result.Length)) != result.Length)
                throw new ArgumentException("Joy-Con 2 震动通道或数据长度无效");
        return result;
    }
}
