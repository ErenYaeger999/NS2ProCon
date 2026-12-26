using System.Runtime.InteropServices;

namespace NS2Pro.Core;

public enum ButtonLayout { Labels, Positions }
public enum TouchpadAction { None, Click, SwipeUp, SwipeDown, SwipeLeft, SwipeRight }
public enum AdvertisementKind { Discovery, Reconnect, WakeConsole, Unknown }
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Stick(double X, double Y);
[StructLayout(LayoutKind.Sequential)]
public readonly record struct StickCalibration(Stick Center, Stick Maximum, Stick Minimum);
public readonly record struct ControllerAdvertisement(AdvertisementKind Kind, ulong TargetAddress);

[StructLayout(LayoutKind.Sequential)]
public struct XboxReport
{
    public ushort Buttons;
    public byte LeftTrigger, RightTrigger;
    public short LeftX, LeftY, RightX, RightY;
}

public sealed record ControllerInput(XboxReport Xbox, Stick Left, Stick Right, Stick UnfilteredLeft, Stick UnfilteredRight,
    byte RightButtons, byte LeftButtons, byte ExtraButtons, int BatteryPercent, bool IsCharging = false, bool HasExternalPower = false)
{
    // Native 0x09 bit order after rear assignments, before Xbox/PS face layout.
    public uint NintendoButtons { get; init; }
    public TouchpadAction Touchpad { get; init; }
}

/// <summary>Pure protocol code. No radio, pairing or flash write operations.</summary>
public static unsafe class ControllerProtocol
{
    public const ushort ManufacturerId = 0x0553;
    public const ushort VendorId = 0x057e;
    public const ushort ProductId = 0x2069;

    public static uint CoreAbi => RustCore.Version;
    public static (uint User, uint Factory) CalibrationSlots(bool right)
    {
        uint index = right ? 2u : 0;
        return (RustCore.ns2p_slot(index), RustCore.ns2p_slot(index + 1));
    }

    public static ControllerModel DiscoveryModel(ReadOnlySpan<byte> data)
    {
        fixed (byte* ptr = data) return RustCore.ns2p_discovery(new(ptr, data.Length));
    }

    public static ControllerAdvertisement? ParseAdvertisement(ReadOnlySpan<byte> data)
    {
        fixed (byte* ptr = data) {
            int kind = RustCore.ns2p_advertisement(new(ptr, data.Length), out var target);
            return kind < 0 ? null : new((AdvertisementKind)kind, target);
        }
    }

    public static Stick UnpackStick(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* ptr = bytes)
            return RustCore.ns2p_stick(new(ptr, bytes.Length), out var stick) != 0
                ? stick : throw new ArgumentException("摇杆数据不完整");
    }

    public static StickCalibration? ParseCalibration(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* ptr = bytes)
            return RustCore.ns2p_calibration(new(ptr, bytes.Length), out var calibration) != 0 ? calibration : null;
    }

    public static Stick Normalize(Stick raw, StickCalibration calibration, double deadzone)
    {
        RustCore.ns2p_normalize(in raw, in calibration, deadzone, out var stick);
        return stick;
    }

    public static RearButtonTarget SingleButton(ControllerInput input) =>
        RustCore.ns2p_single_button((uint)(input.RightButtons | input.LeftButtons << 8 | input.ExtraButtons << 16));

    public static XboxReport PreviewButton(RearButtonTarget target, ButtonLayout layout)
    {
        RustCore.ns2p_preview(target, layout, out var report);
        return report;
    }

    public static ControllerInput Decode(ReadOnlySpan<byte> data, StickCalibration leftCalibration,
        StickCalibration rightCalibration, ButtonLayout layout, double deadzone = .06, RearButtonMapping rear = default) =>
        DecodeReport(data, InputReportSource.Native, 0, new(leftCalibration, rightCalibration, deadzone, layout, rear.GL, rear.GR));

    public static ControllerInput DecodeCommon(ReadOnlySpan<byte> data, StickCalibration leftCalibration,
        StickCalibration rightCalibration, ButtonLayout layout, double deadzone, byte powerInfo, RearButtonMapping rear = default) =>
        DecodeReport(data, InputReportSource.Common, powerInfo, new(leftCalibration, rightCalibration, deadzone, layout, rear.GL, rear.GR));

    private static ControllerInput DecodeReport(ReadOnlySpan<byte> data, InputReportSource source, byte power, in RustCore.Config config)
    {
        fixed (byte* ptr = data) {
            if (RustCore.ns2p_decode(new(ptr, data.Length), source, power, in config, out var value) == 0)
                throw new ArgumentException(source == InputReportSource.Common ? "公共输入报告不完整" : "Pro 输入报告不完整");
            return ToInput(value);
        }
    }

    internal static ControllerInput ToInput(in RustCore.Input value) =>
        new(value.Xbox, value.Left, value.Right, value.UnfilteredLeft, value.UnfilteredRight,
            value.RightButtons, value.LeftButtons, value.ExtraButtons, value.Battery, value.Charging != 0,
            value.Plugged != 0) { NintendoButtons = value.NintendoButtons };

    public static byte[] CalibrationReadRequest(uint address) =>
        RustCore.Request(RustCore.Command.Read, address, nameof(address));

    public static bool IsPressed(string name, ControllerInput? state)
    {
        int r=state?.RightButtons??0,l=state?.LeftButtons??0,e=state?.ExtraButtons??0;
        return name switch {
            "B"=>(r&1)!=0,"A"=>(r&2)!=0,"Y"=>(r&4)!=0,"X"=>(r&8)!=0,"R"=>(r&16)!=0,"ZR"=>(r&32)!=0,"+"=>(r&64)!=0,"RS"=>(r&128)!=0,
            "↓"=>(l&1)!=0,"→"=>(l&2)!=0,"←"=>(l&4)!=0,"↑"=>(l&8)!=0,"L"=>(l&16)!=0,"ZL"=>(l&32)!=0,"−"=>(l&64)!=0,"LS"=>(l&128)!=0,
            "HOME"=>(e&1)!=0,"截图" or "□"=>(e&2)!=0,"GR"=>(e&4)!=0,"GL"=>(e&8)!=0,"C"=>(e&16)!=0,_=>false
        };
    }

    public static byte[] ParseCalibrationResponse(ReadOnlySpan<byte> response, uint address)
    {
        var calibration = new byte[11];
        fixed (byte* src = response, dst = calibration)
            if (RustCore.ns2p_response(new(src, response.Length), address, new(dst, calibration.Length)) != calibration.Length)
                throw new InvalidDataException("手柄返回的校准数据与请求不符");
        return calibration;
    }
}
