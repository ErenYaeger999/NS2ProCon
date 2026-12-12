using System.Buffers.Binary;
using NS2Pro.Core;
using Key = NS2Pro.Core.RearButtonTarget;

internal static class RearButtonChecks
{
    private static readonly StickCalibration Center = new(new(2048, 2048), new(2047, 2047), new(2048, 2048));

    private static ControllerInput Native(byte right = 0, byte left = 0, byte extra = 0,
        RearButtonMapping rear = default, ButtonLayout layout = ButtonLayout.Labels) =>
        ControllerProtocol.Decode([0, 0x17, right, left, extra, 0, 8, 128, 0, 8, 128], Center, Center, layout, rear: rear);

    private static ControllerInput Common(uint buttons, RearButtonMapping rear, ButtonLayout layout)
    {
        byte[] packet = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 8, 128, 0, 8, 128];
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), buttons);
        return ControllerProtocol.DecodeCommon(packet, Center, Center, layout, .06, 0x17, rear);
    }

    public static int Run()
    {
        int passed = 0;
        void Check(bool ok, string description) {
            if (!ok) throw new Exception("Rear buttons: " + description);
            passed++;
        }

        // Order is part of the saved settings format. The last two columns are the
        // logical button masks before accounting for layout, D-pad and trigger bytes.
        (Key Target, byte Right, byte Left, int CommonBit, ushort Xbox, uint DualSense)[] keys = [
            (Key.A,     0x02, 0,  3, 0x1000, 0x0020), (Key.B,   0x01, 0,  2, 0x2000, 0x0040),
            (Key.X,     0x08, 0,  1, 0x4000, 0x0010), (Key.Y,   0x04, 0,  0, 0x8000, 0x0080),
            (Key.L, 0, 0x10, 22, 0x0100, 0x0100), (Key.R, 0x10, 0, 6, 0x0200, 0x0200),
            (Key.ZL, 0, 0x20, 23, 0, 0x0400), (Key.ZR, 0x20, 0, 7, 0, 0x0800),
            (Key.Plus, 0x40, 0, 9, 0x0010, 0x2000), (Key.Minus, 0, 0x40, 8, 0x0020, 0x1000),
            (Key.LS, 0, 0x80, 11, 0x0040, 0x4000), (Key.RS, 0x80, 0, 10, 0x0080, 0x8000),
            (Key.Up, 0, 8, 17, 1, 0), (Key.Down, 0, 1, 16, 2, 0),
            (Key.Left, 0, 4, 19, 4, 0), (Key.Right, 0, 2, 18, 8, 0)];
        Check(Enum.GetValues<Key>().Length == 17 && (int)Key.None == 0 &&
            keys.Select((key, index) => (int)key.Target == index + 1).All(same => same), "stable persisted button identifiers");

        foreach (var key in keys)
        foreach (var layout in Enum.GetValues<ButtonLayout>()) {
            var logical = layout == ButtonLayout.Labels ? key.Target : key.Target switch {
                Key.A => Key.B, Key.B => Key.A, Key.X => Key.Y, Key.Y => Key.X, _ => key.Target };
            var masks = keys.Single(k => k.Target == logical);
            var expected = new XboxReport {
                Buttons = masks.Xbox, LeftTrigger = (byte)(logical == Key.ZL ? 255 : 0),
                RightTrigger = (byte)(logical == Key.ZR ? 255 : 0)
            };
            var physical = Native(key.Right, key.Left, layout: layout);
            Check(physical == Common(1u << key.CommonBit, default, layout) &&
                ControllerProtocol.SingleButton(physical) == key.Target, $"capture physical {key.Target} under {layout}");
            Check(physical.Xbox.Equals(expected) && ControllerProtocol.PreviewButton(key.Target, layout).Equals(expected),
                $"preview matches pressing {key.Target} under {layout}");

            foreach (bool gl in new[] { true, false }) {
                var mapping = gl ? new RearButtonMapping(key.Target, Key.None) : new RearButtonMapping(Key.None, key.Target);
                byte extra = (byte)(gl ? 8 : 4);
                var report = Native(extra: extra, rear: mapping, layout: layout);
                string name = $"{(gl ? "GL" : "GR")} to {key.Target} under {layout}";
                Check(report == Common(1u << (gl ? 25 : 24), mapping, layout) && report.Xbox.Equals(expected),
                    "native and FD2 Xbox output " + name);
                Check(report.RightButtons == 0 && report.LeftButtons == 0 && report.ExtraButtons == extra &&
                    ControllerProtocol.SingleButton(report) == Key.None, "physical input remains unchanged " + name);
                var wire = DualSenseWire.Input(report.Xbox);
                Check(BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(4)) == masks.DualSense &&
                    wire[8] == (expected.Buttons & 15) && wire[9] == expected.LeftTrigger && wire[10] == expected.RightTrigger,
                    "DualSense buttons, directions and triggers " + name);
            }
        }

        var invalid = new RearButtonMapping((Key)(-1), (Key)99);
        Check(invalid.Normalized() == default && new RearButtonMapping(Key.R, (Key)99).Normalized() == new RearButtonMapping(Key.R, Key.None) &&
            Native(extra: 31, rear: invalid).Xbox.Equals(default(XboxReport)) && Native(extra: 31).Xbox.Equals(default(XboxReport)),
            "missing and unknown assignments never synthesize input");
        Check(ControllerProtocol.PreviewButton(Key.None, ButtonLayout.Positions).Equals(default(XboxReport)) &&
            ControllerProtocol.PreviewButton((Key)99, ButtonLayout.Labels).Equals(default(XboxReport)), "invalid preview stays neutral");
        Check(ControllerProtocol.SingleButton(Native()) == Key.None && ControllerProtocol.SingleButton(Native(3)) == Key.None &&
            ControllerProtocol.SingleButton(Native(2, 16)) == Key.None, "capture rejects empty states and chords across either byte");
        foreach (byte extra in new byte[] { 1, 2, 4, 8, 16 })
            Check(ControllerProtocol.SingleButton(Native(2, extra: extra)) == Key.None, $"special button {extra} blocks capture");
        Check(ControllerProtocol.SingleButton(Native(2, extra: 0xe0)) == Key.A, "reserved extra bits do not block capture");

        var shared = new RearButtonMapping(Key.A, Key.A);
        Check(Native(2, extra: 12, rear: shared).Xbox.Buttons == 0x1000 &&
            Native(extra: 12, rear: shared).Xbox.Buttons == 0x1000 && Native(extra: 4, rear: shared).Xbox.Buttons == 0x1000 &&
            Native(2, rear: shared).Xbox.Buttons == 0x1000 && Native(rear: shared).Xbox.Buttons == 0,
            "releasing one of three sources keeps the target pressed until the last release");
        var combo = Native(0x10, 0x20, 12, new(Key.ZL, Key.Plus));
        Check(combo.Xbox is { Buttons: 0x210, LeftTrigger: 255 } && combo.RightButtons == 0x10 && combo.LeftButtons == 0x20,
            "both paddles combine with an existing trigger and shoulder without changing physical input");
        Check(Native(extra: 8, rear: new(Key.B, Key.A)).Xbox.Buttons == 0x2000 &&
            Native(extra: 8, rear: new(Key.ZR, Key.A)).Xbox is { Buttons: 0, RightTrigger: 255 } &&
            Native(extra: 8, rear: new(Key.None, Key.A)).Xbox.Equals(default(XboxReport)),
            "changing or disabling a held assignment cannot latch its previous target");

        var direction = new RearButtonMapping(Key.Up, Key.Left);
        Check(Native(extra: 12, rear: direction).Xbox.Buttons == 5 &&
            Native(left: 1, extra: 12, rear: direction).Xbox.Buttons == 4 &&
            Native(left: 2, extra: 12, rear: direction).Xbox.Buttons == 1 &&
            Native(left: 3, extra: 12, rear: direction).Xbox.Buttons == 0 &&
            Native(left: 3, rear: direction).Xbox.Buttons == 10, "only opposing axes cancel and releasing the rear buttons restores held directions");
        Check(Native(extra: 12, rear: new(Key.Left, Key.Right)).Xbox.Buttons == 0 &&
            Native(extra: 12, rear: new(Key.Down, Key.Up)).Xbox.Buttons == 0, "opposite rear targets cancel each other");
        Check(Native(left: 0x0f).Xbox.Buttons == 15 && Native(left: 0x0f, extra: 8, rear: direction).Xbox.Buttons == 12 &&
            Native(left: 0x0f, extra: 4, rear: direction).Xbox.Buttons == 3, "untouched axes retain native behavior");
        return passed;
    }
}
