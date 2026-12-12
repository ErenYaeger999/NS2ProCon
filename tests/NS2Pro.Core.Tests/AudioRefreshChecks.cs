using NS2Pro.Core;

internal static class AudioRefreshChecks
{
    private const string Pad = "virtual-output", Speakers = "speakers", Headset = "headset";
    private static readonly AudioSlot Main = new(AudioFlow.Render, AudioRole.Console);
    private static readonly AudioSlot Media = new(AudioFlow.Render, AudioRole.Multimedia);

    public static int Run()
    {
        int passed = 0;
        void Check(bool ok, string description) {
            if (!ok) throw new Exception("Audio refresh: " + description);
            passed++;
        }
        var routes = new FakeAudio();
        foreach (var invalid in new string?[] { Headset, null, "" }) {
            routes.Defaults[Media] = invalid;
            Check(!routes.Refresh() && routes.Writes.Count == 0, "different or missing playback defaults prevent switching");
        }
        routes.Defaults[Main] = routes.Defaults[Media] = Pad.ToUpperInvariant();
        Check(!routes.Refresh() && routes.Writes.Count == 0, "the virtual endpoint cannot be its own fallback");

        foreach (bool linked in new[] { false, true }) {
            routes = new() { Linked = linked };
            Check(routes.Refresh() && routes.Both(Speakers) && routes.Writes.Count == (linked ? 2 : 4),
                "independent and linked defaults both return to the speakers without redundant writes");
            Check(routes.Writes.All(w => (w.Slot == Main || w.Slot == Media) &&
                (w.Expected == Speakers && w.Target == Pad || w.Expected == Pad && w.Target == Speakers)),
                "only ordinary playback roles change, always with the expected endpoint");
        }

        routes = new() { IgnoreWrites = true };
        Check(!routes.Refresh() && routes.Both(Speakers), "a successful setter without an observed switch cannot report success");
        routes = new() { Linked = true };
        routes.AfterWrite = write => {
            if (write.Target == Pad) routes.Defaults[Media] = Headset;
        };
        Check(!routes.Refresh() && routes.Both(Headset) && routes.Writes.Last().Target == Headset,
            "a user's intervening choice survives a linked Console restore");

        routes = new();
        routes.AfterWrite = write => {
            if (write.Target == Pad) routes.Defaults[Main] = routes.Defaults[Media] = Headset;
        };
        Check(!routes.Refresh() && routes.Both(Headset) && routes.Writes.Count == 1,
            "a manual switch between setters stops the refresh without overwriting either choice");

        routes = new();
        bool failed = false;
        routes.AfterWrite = write => {
            if (write.Slot == Media && write.Target == Pad) throw new IOException("setter failed after writing");
        };
        try { routes.Refresh(); } catch (IOException) { failed = true; }
        Check(failed && routes.Both(Speakers), "an exception after the second change still restores both roles");

        routes = new() { Linked = true };
        int restores = 0;
        routes.AfterWrite = write => {
            if (write.Target != Speakers || ++restores > 1) return;
            routes.Defaults[Main] = routes.Defaults[Media] = Pad;
            throw new IOException("transient device enumeration error");
        };
        Check(routes.Refresh() && routes.Both(Speakers) && restores == 2,
            "a failed first restoration is retried against the current defaults");

        routes = new() { RejectMediaRestore = true };
        Check(!routes.Refresh() && routes.Defaults[Main] == Speakers && routes.Defaults[Media] == Pad &&
            routes.Writes.Count <= 8, "a missing restore target causes bounded retries and never reports partial success");

        routes = new() { Linked = true };
        using var cancel = new CancellationTokenSource();
        routes.AfterWrite = write => {
            if (write.Target == Pad) {
                // Cancellation can arrive before an accepted write becomes visible.
                routes.Defaults[Main] = routes.Defaults[Media] = Speakers;
                routes.DelayedSwitch = 3;
                cancel.Cancel();
            }
        };
        bool cancelled = false;
        try { routes.Refresh(cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled && routes.DelayedSwitch == 0 && routes.Both(Speakers) && routes.Writes.Last().Target == Speakers,
            "cancellation cannot skip cleanup of a late linked switch");
        return passed;
    }

    private sealed class FakeAudio
    {
        internal readonly Dictionary<AudioSlot, string?> Defaults = AudioDefaultPolicy.Slots.ToDictionary(
            s => s, s => (string?)(s == Main || s == Media ? Speakers : "unrelated"));
        internal readonly List<AudioRestore> Writes = [];
        internal bool Linked, IgnoreWrites, RejectMediaRestore;
        internal int DelayedSwitch;
        internal Action<AudioRestore>? AfterWrite;
        internal bool Both(string device) => Defaults[Main] == device && Defaults[Media] == device;
        internal bool Refresh(CancellationToken token = default) =>
            AudioOutputRefresh.RunAsync(Pad, Read, Change, token).GetAwaiter().GetResult();

        private IReadOnlyDictionary<AudioSlot, string?> Read()
        {
            if (DelayedSwitch > 0 && --DelayedSwitch == 0) Defaults[Main] = Defaults[Media] = Pad;
            return Defaults;
        }

        private bool Change(AudioRestore write)
        {
            Writes.Add(write);
            if (Defaults[write.Slot] != write.Expected) return false;
            if (RejectMediaRestore && write.Slot == Media && write.Target == Speakers) return false;
            if (IgnoreWrites) return true;
            Defaults[write.Slot] = write.Target;
            if (Linked && write.Slot == Main) Defaults[Media] = write.Target;
            AfterWrite?.Invoke(write);
            return true;
        }
    }
}
