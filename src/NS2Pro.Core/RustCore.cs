using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]

namespace NS2Pro.Core;

// Mirror native/NS2ProCore/include/ns2pro_core.h. No pin survives a single call.
internal static unsafe class RustCore
{
    private const string Library = "ns2pro_core.dll";
    internal const uint AbiVersion = 3;

    static RustCore()
    {
        uint* sizes = stackalloc uint[] {
            (uint)sizeof(Bytes), (uint)sizeof(Stick), (uint)sizeof(StickCalibration), (uint)sizeof(Config),
            (uint)sizeof(XboxReport), (uint)sizeof(Input), (uint)sizeof(MotionVector), (uint)sizeof(Reading),
            (uint)sizeof(Tracker), (uint)sizeof(Sequence), (uint)sizeof(HapticMotor), (uint)sizeof(HapticFrame), (uint)sizeof(JoySet),
            (uint)sizeof(PcmStream)
        };
        if (ns2p_abi_version() != AbiVersion || ns2p_check_layout(sizes) == 0)
            throw new BadImageFormatException("共享核心与连接器版本不匹配，请完整解压或重新安装。");
    }

    // Reading this property runs the ABI and structure-size checks once at startup.
    internal static uint Version => AbiVersion;

    [StructLayout(LayoutKind.Sequential)]
    internal struct PcmStream
    {
        public fixed sbyte History[64 * 2];
        public uint Pending, Stride;
        public fixed uint Band[2];
    }

    internal enum Command : uint { Read, Feature, Select, Start, RestoreJoy }
    internal enum OutputKind : uint { Nintendo, DualSense }
    internal enum MotionEvent : uint { Rejected, Sample, Moving, Progress, Unstable, Completed, Timeout }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Bytes(byte* pointer, int length)
    {
        private readonly byte* data = pointer;
        private readonly nuint size = (nuint)length;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Config(StickCalibration Left, StickCalibration Right, double Deadzone,
        ButtonLayout Layout, RearButtonTarget GL, RearButtonTarget GR);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Input
    {
        internal Stick Left, Right, UnfilteredLeft, UnfilteredRight;
        internal XboxReport Xbox;
        internal uint NintendoButtons;
        internal byte RightButtons, LeftButtons, ExtraButtons, Battery, Charging, Plugged;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Sequence
    {
        private long observedAt;
        private uint counter;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Reading
    {
        internal uint Sequence, DeviceTimestamp;
        internal double Temperature;
        internal MotionVector Gyroscope, Acceleration;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Tracker
    {
        internal Reading Last;
        internal MotionVector Bias, Gyroscope;
        private MotionVector sum, squares, acceleration;
        internal long Received;
        private long started, stable;
        internal double Progress;
        private uint count;
        internal uint Active;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JoyHalf
    {
        private Stick stick;
        private long at;
        private byte buttons, shared;
        internal byte Power, HasPower;
        internal int? Battery => HasPower == 0 ? null : Math.Min(100, ((Power >> 2) & 15) * 10);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JoySet
    {
        internal JoyHalf Left, Right;
    }

    internal static byte[] Request(Command kind, uint argument, string parameter)
    {
        var result = new byte[kind is Command.Read or Command.Start ? 16 : 12];
        fixed (byte* dst = result)
            if (ns2p_command(kind, argument, new(dst, result.Length)) != result.Length)
                throw new ArgumentOutOfRangeException(parameter);
        return result;
    }

    internal static byte[] Output(OutputKind kind, uint buttons, XboxReport report, MotionState? motion)
    {
        var result = new byte[kind == OutputKind.Nintendo ? SwitchProWire.InputSize : 33];
        var gyro = motion?.Gyroscope ?? default;
        var accel = motion?.Acceleration ?? default;
        fixed (byte* dst = result)
            if (ns2p_output(kind, buttons, report, motion is null ? null : &gyro,
                    motion is null ? null : &accel, new(dst, result.Length)) != result.Length)
                throw new InvalidDataException("生成手柄输出报告失败");
        return result;
    }

    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint ns2p_abi_version();
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint ns2p_check_layout(uint* sizes);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ns2p_advertisement(Bytes data, out ulong target);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint ns2p_command(Command kind, uint argument, Bytes output);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_slot(uint index);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_response(Bytes data, uint address, Bytes output);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_stick(Bytes data, out Stick value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_calibration(Bytes data, out StickCalibration value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_normalize(in Stick raw, in StickCalibration cal, double deadzone, out Stick value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern RearButtonTarget ns2p_single_button(uint raw);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_preview(RearButtonTarget id, ButtonLayout layout, out XboxReport value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_decode(Bytes data, InputReportSource source, byte power, in Config config, out Input value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_accept(ref Sequence seq, Bytes data, long at, long now, long hz);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern InputStreamAction ns2p_action(uint started, uint receiving, uint retried, double age);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_fresh(long at, long now, long hz);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_valid_bias(in MotionVector bias);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_motion(Bytes data, ControllerGrip grip, out Reading value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_begin(ref Tracker state, long at, long hz);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void ns2p_cancel(ref Tracker state);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern MotionEvent ns2p_submit(ref Tracker state, Bytes data, long at, long hz, ControllerGrip grip);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint ns2p_output(OutputKind kind, uint buttons, in XboxReport report, MotionVector* gyro, MotionVector* accel, Bytes output);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_xbox(byte low, byte high, out HapticFrame value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_rumble(in HapticFrame frame, byte sequence, double strength, Bytes output);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ns2p_feedback(Bytes data, out HapticFrame value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_pcm_stream(ref PcmStream state, Bytes block, uint legacy, out HapticFrame value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long ns2p_duration(HapticTest pattern);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long ns2p_step(HapticTest pattern, long elapsed, out HapticFrame value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ControllerModel ns2p_discovery(Bytes data);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern byte ns2p_report(ControllerGrip grip);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void ns2p_joy_reset(ref JoySet state);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_joy_ready(in JoySet state, long at, long hz);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_joy_submit(ref JoySet state, byte source, Bytes data,
        long at, long hz, in Config config, out Input value);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint ns2p_joy_rumble(Bytes packet, uint left, Bytes output);
}
