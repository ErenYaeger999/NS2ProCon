namespace NS2Pro.Core;

public enum AudioFlow { Render, Capture }
public enum AudioRole { Console, Multimedia, Communications }
public readonly record struct AudioSlot(AudioFlow Flow, AudioRole Role);
public sealed record AudioEndpoint(string Id, Guid Container, bool Active, AudioFlow Flow);
public sealed record AudioRestore(AudioSlot Slot, string Expected, string Target);
public readonly record struct AudioRecovery(IReadOnlyList<AudioRestore> Changes, bool OutputStable, bool CaptureConfirmed);

/// <summary>Remember each role independently; restore only the protected virtual endpoint.</summary>
public sealed class AudioDefaultPolicy(IReadOnlyDictionary<AudioSlot, string?> original)
{
    private readonly Dictionary<AudioSlot, string?> preferred = new(original);
    private TimeSpan? firstRenderClaim, stableSince;
    private bool sawCaptureClaim, startupComplete;
    private readonly Dictionary<AudioSlot, string?> lastOutput = [];
    public static IEnumerable<AudioSlot> Slots => Enum.GetValues<AudioFlow>()
        .SelectMany(flow => Enum.GetValues<AudioRole>().Select(role => new AudioSlot(flow, role)));

    // Call once per sample, including after writes. Only observations count as confirmation.
    public AudioRecovery Observe(IReadOnlyDictionary<AudioSlot, string?> current, IReadOnlySet<string> owned,
        IReadOnlySet<string> active, bool hasRender, bool hasCapture, TimeSpan elapsed)
    {
        var changes = Reconcile(current, owned, active);
        bool renderPending = !hasRender, capturePending = !hasCapture;
        foreach (var slot in Slots) {
            var now = current.GetValueOrDefault(slot);
            bool claimed = now is not null && owned.Contains(now);
            bool unresolved = now is null ? preferred.GetValueOrDefault(slot) is not null : claimed || !active.Contains(now);
            if (slot.Flow == AudioFlow.Capture) {
                sawCaptureClaim |= claimed;
                capturePending |= unresolved;
            } else {
                if (claimed) firstRenderClaim ??= elapsed;
                renderPending |= unresolved;
                if (!string.Equals(now, lastOutput.GetValueOrDefault(slot), StringComparison.OrdinalIgnoreCase))
                    stableSince = null;
                lastOutput[slot] = now;
            }
        }

        // Windows can apply the render default twice as the two halves of a USB headset
        // finish registering. Coalesce only this first burst, never a later user change.
        if (!startupComplete && hasCapture && !sawCaptureClaim && firstRenderClaim is { } first &&
            elapsed - first < TimeSpan.FromMilliseconds(1100))
            changes = changes.Where(c => c.Slot.Flow != AudioFlow.Render).ToArray();

        if (renderPending || !lastOutput.Values.Any(id => id is not null)) stableSince = null;
        else stableSince ??= elapsed;
        bool stable = stableSince is { } since && elapsed - since >= TimeSpan.FromMilliseconds(1250);
        startupComplete |= stable;
        return new(changes, stable, !capturePending);
    }

    public IReadOnlyList<AudioRestore> Reconcile(IReadOnlyDictionary<AudioSlot, string?> current,
        IReadOnlySet<string> owned, IReadOnlySet<string> active)
    {
        var changes = new List<AudioRestore>();
        foreach (var slot in Slots) {
            string? now = current.GetValueOrDefault(slot);
            if (now is null) continue;
            if (!owned.Contains(now)) {
                // A different headset, microphone or audio router becomes the new preference.
                // A freshly enumerating endpoint may not yet have an ownership identity.
                if (active.Contains(now)) preferred[slot] = now;
                continue;
            }
            string? target = preferred.GetValueOrDefault(slot);
            if (target is not null && !owned.Contains(target) && active.Contains(target))
                changes.Add(new(slot, now, target));
        }
        return changes;
    }
}
