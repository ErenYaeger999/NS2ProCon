namespace NS2Pro.Core;

/// <summary>One user-confirmed refresh of the two ordinary playback defaults.
/// The caller serializes this with automatic protection and verifies controller ownership.</summary>
public static class AudioOutputRefresh
{
    private static readonly AudioSlot[] Playback = [
        new(AudioFlow.Render, AudioRole.Console), new(AudioFlow.Render, AudioRole.Multimedia)];

    private static bool Same(string? id, string expected) => string.Equals(id, expected, StringComparison.OrdinalIgnoreCase);
    private static bool Both(IReadOnlyDictionary<AudioSlot, string?> state, string id) =>
        Playback.All(slot => Same(state.GetValueOrDefault(slot), id));

    public static async Task<bool> RunAsync(string controllerId, Func<IReadOnlyDictionary<AudioSlot, string?>> read,
        Func<AudioRestore, bool> change, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var initial = read();
        string? original = initial.GetValueOrDefault(Playback[0]);
        if (string.IsNullOrWhiteSpace(controllerId) || string.IsNullOrWhiteSpace(original) ||
            Same(original, controllerId) || !Both(initial, original)) return false;

        bool Unchanged(IReadOnlyDictionary<AudioSlot, string?> state) =>
            Playback.All(s => Same(state.GetValueOrDefault(s), original) || Same(state.GetValueOrDefault(s), controllerId));

        bool attempted = false, switched = false, restored = false;
        try {
            foreach (var slot in Playback) {
                // Setting Console may already have moved Multimedia too.
                var current = read();
                token.ThrowIfCancellationRequested();
                if (!Unchanged(current)) return false;
                if (Same(current.GetValueOrDefault(slot), controllerId)) continue;
                attempted = true; // A failing setter can still have changed the endpoint.
                if (!change(new(slot, original, controllerId))) return false;
            }
            if (!attempted) return false;
            for (int sample = 0; sample <= 5; sample++) {
                if (sample > 0) await Task.Delay(70, token).ConfigureAwait(false);
                var current = read();
                if (!Unchanged(current)) return false;
                switched |= Both(current, controllerId);
            }
        } finally {
            // Cancellation must not strand playback on the temporary device.
            if (attempted) restored = await RestoreAsync(controllerId, original, switched, read, change).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        return switched && restored;
    }

    private static async Task<bool> RestoreAsync(string controllerId, string original, bool switched,
        Func<IReadOnlyDictionary<AudioSlot, string?>> read, Func<AudioRestore, bool> change)
    {
        for (int pass = 0; pass <= 5; pass++) {
            if (pass > 0) await Task.Delay(70).ConfigureAwait(false);
            foreach (var slot in Playback) {
                try {
                    var current = read();
                    // If a write was interrupted before observation, keep looking for a late switch.
                    if (Both(current, original)) {
                        if (switched && pass > 0) return true;
                        break;
                    }
                    if (pass == 5 || !Same(current.GetValueOrDefault(slot), controllerId)) continue;
                    // Respect a new manual selection on the other role, including linked writes.
                    var other = slot == Playback[0] ? Playback[1] : Playback[0];
                    var choice = current.GetValueOrDefault(other);
                    string target = string.IsNullOrWhiteSpace(choice) || Same(choice, controllerId) ? original : choice;
                    change(new(slot, controllerId, target));
                } catch (Exception) {
                    // Let a failed Console write settle before touching Multimedia. If it
                    // keeps failing, still give the other role its own recovery attempts.
                    if (pass == 0) break;
                }
            }
        }
        return false;
    }
}
