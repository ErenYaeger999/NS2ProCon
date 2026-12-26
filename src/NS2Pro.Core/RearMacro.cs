using System.Diagnostics;
using System.Numerics;

namespace NS2Pro.Core;

// Steps use the labels on the physical pad. The output layout is applied on playback.
public sealed record MacroStep(RearButtonTarget[] Buttons, int HoldMs = 80, int GapMs = 60);

public sealed record RearMacro(MacroStep[] Steps, bool Repeat = false)
{
    public const int MaxSteps = 32, MinHold = 30, MaxHold = 3000, MaxGap = 3000, MaxButtons = 4;

    public RearMacro? ValidatedCopy()
    {
        if (Steps is not { Length: > 0 and <= MaxSteps }) return null;
        var copy = new MacroStep[Steps.Length];
        for (int i = 0; i < Steps.Length; i++) {
            var step = Steps[i];
            if (step?.Buttons is not { Length: > 0 and <= MaxButtons } ||
                step.HoldMs is < MinHold or > MaxHold || step.GapMs is < 0 or > MaxGap) return null;
            var bits = MacroButtons.Mask(step.Buttons);
            if (!MacroButtons.Valid(bits) || BitOperations.PopCount(bits) != step.Buttons.Length) return null;
            copy[i] = step with { Buttons = [.. step.Buttons] };
        }
        return new(copy, Repeat);
    }
}

internal static class MacroButtons
{
    // Ask the same Rust decoder that handles single assignments for the bit order.
    private static readonly RearButtonTarget[] Targets = Enumerable.Range(0, 16)
        .Select(i => RustCore.ns2p_single_button(1u << i)).ToArray();
    private static readonly XboxReport[] Labels = Map(ButtonLayout.Labels), Positions = Map(ButtonLayout.Positions);
    private static XboxReport[] Map(ButtonLayout layout) =>
        Targets.Select(t => ControllerProtocol.PreviewButton(t, layout)).ToArray();

    public static uint Mask(RearButtonTarget[] buttons)
    {
        uint bits = 0;
        foreach (var button in buttons) {
            int bit = Array.IndexOf(Targets, button);
            if (bit < 0) return 0;
            bits |= 1u << bit;
        }
        return bits;
    }

    public static RearButtonTarget[] TargetsFor(uint bits) =>
        Targets.Where((_, i) => (bits & (1u << i)) != 0).ToArray();
    public static bool Valid(uint bits) => bits != 0 && BitOperations.PopCount(bits) <= RearMacro.MaxButtons &&
        (bits & 0x0900) != 0x0900 && (bits & 0x0600) != 0x0600;

    public static ControllerInput Merge(ControllerInput input, ButtonLayout layout, uint added, uint consumed)
    {
        uint native = (input.NintendoButtons & ~consumed) | added;
        if ((added & 0x0900) != 0 && (native & 0x0900) == 0x0900) native &= ~0x0900u;
        if ((added & 0x0600) != 0 && (native & 0x0600) == 0x0600) native &= ~0x0600u;
        if (native == input.NintendoButtons) return input;
        var pad = input.Xbox;
        pad.Buttons = 0;
        pad.LeftTrigger = pad.RightTrigger = 0;
        var mapping = layout == ButtonLayout.Labels ? Labels : Positions;
        for (uint keys = native & 0xffff; keys != 0; keys &= keys - 1) {
            var key = mapping[BitOperations.TrailingZeroCount(keys)];
            pad.Buttons |= key.Buttons;
            pad.LeftTrigger |= key.LeftTrigger;
            pad.RightTrigger |= key.RightTrigger;
        }
        return input with { NintendoButtons = native, Xbox = pad };
    }
}

/// <summary>Runs only on accepted physical frames. No timer can re-press a key after reset.</summary>
public sealed class RearMacroPlayer
{
    private readonly Track gl = new(), gr = new();

    public void Reset() { gl.Reset(); gr.Reset(); }

    public ControllerInput Apply(ControllerInput input, ButtonLayout layout, RearMacro? left, RearMacro? right, long at)
    {
        if (left is null && right is null) { Reset(); return input; }
        uint add = gl.Sample(left, (input.ExtraButtons & 8) != 0, at) |
            gr.Sample(right, (input.ExtraButtons & 4) != 0, at);
        uint suppress = (left is null ? 0u : 8u) | (right is null ? 0u : 4u);
        return MacroButtons.Merge(input, layout, add, suppress << 16);
    }

    private sealed class Track
    {
        private RearMacro? macro;
        private int index;
        private bool pressed, gap;
        private long deadline;
        private uint keys;

        public void Reset() { macro = null; index = -1; }

        public uint Sample(RearMacro? binding, bool down, long now)
        {
            if (binding is null) { Reset(); return 0; }
            if (!ReferenceEquals(macro, binding)) {
                // A held button on reconnect or rebinding isn't a fresh press.
                macro = binding; pressed = down; index = -1;
            }
            bool start = down && !pressed;
            pressed = down;
            if (binding.Repeat && !down) { index = -1; return 0; }
            if (index >= 0 && now >= deadline) {
                var step = binding.Steps[index];
                if (!gap && step.GapMs > 0) {
                    gap = true;
                    deadline += Ticks(step.GapMs);
                    return 0;
                }
                if (++index == binding.Steps.Length) index = binding.Repeat ? 0 : -1;
                if (index >= 0) BeginStep(binding.Steps[index], Math.Max(deadline, now - Ticks(10)));
            }
            if (index < 0 && start) {
                index = 0;
                BeginStep(binding.Steps[0], now);
            }
            return index < 0 || gap ? 0 : keys;
        }

        private static long Ticks(int ms) => ms * Stopwatch.Frequency / 1000;
        private void BeginStep(MacroStep step, long at)
        {
            gap = false;
            keys = MacroButtons.Mask(step.Buttons);
            deadline = at + Ticks(step.HoldMs);
        }
    }
}
