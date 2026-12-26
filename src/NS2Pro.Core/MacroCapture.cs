using System.Diagnostics;

namespace NS2Pro.Core;

/// <summary>Records changes to the physical game-button chord before any mapping.
/// Closing the capture is serialized with the next input frame by its owner.</summary>
public sealed class MacroCapture(Func<MacroCapture, bool, MacroStep[]> close) : IDisposable
{
    private readonly List<MacroStep> steps = [];
    private volatile int count;
    private volatile bool invalid, cancelled;
    private bool armed, done;
    private uint held;
    private long changedAt;

    public int Count => count;
    public bool InvalidInput => invalid;
    public bool Cancelled => cancelled;
    public bool IsFull => count >= RearMacro.MaxSteps;
    public MacroStep[] Finish() => close(this, true);
    public void Dispose() => close(this, false);

    public void Observe(ControllerInput input, long at)
    {
        if (done || IsFull) return;
        uint keys = (uint)(input.RightButtons | input.LeftButtons << 8);
        if (!armed) {
            armed = keys == 0 && (input.ExtraButtons & 31) == 0;
            return;
        }
        if (keys == held) return;
        if (held != 0) Append(at);
        else if (steps.Count != 0) {
            int delay = Elapsed(at);
            if (delay > RearMacro.MaxGap) invalid = true;
            steps[^1] = steps[^1] with { GapMs = Math.Clamp(delay, 0, RearMacro.MaxGap) };
        }
        if (keys != 0 && !MacroButtons.Valid(keys)) {
            invalid = true;
            armed = false;
            keys = 0;
        }
        held = IsFull ? 0 : keys;
        changedAt = at;
    }

    private int Elapsed(long at) => (int)Math.Round(Stopwatch.GetElapsedTime(changedAt, at).TotalMilliseconds);
    private void Append(long at)
    {
        int hold = Elapsed(at);
        if (hold > RearMacro.MaxHold) invalid = true;
        steps.Add(new(MacroButtons.TargetsFor(held), Math.Clamp(hold, RearMacro.MinHold, RearMacro.MaxHold), 0));
        count = steps.Count;
    }

    public MacroStep[] Complete(bool save, long at)
    {
        if (done) return [];
        done = true;
        cancelled = !save;
        if (!save) return [];
        if (held != 0 && !IsFull) Append(at);
        // Leave a release between cycles when the user enables held repeat.
        if (steps.Count != 0) steps[^1] = steps[^1] with { GapMs = 60 };
        return [.. steps];
    }
}
