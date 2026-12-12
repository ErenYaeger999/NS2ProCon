using NS2Pro.Core;

internal static class AudioDefaultChecks
{
    public static int Run()
    {
        int passed = 0;
        void Check(bool value, string text) { if (!value) throw new Exception("Audio defaults: " + text); passed++; }
        var original = AudioDefaultPolicy.Slots.ToDictionary(s => s, s => (string?)$"original-{s.Flow}-{s.Role}");
        var policy = new AudioDefaultPolicy(original);
        var current = new Dictionary<AudioSlot, string?>(original);
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "controller-out", "controller-in" };
        var active = original.Values.Select(s => s!).Concat(owned).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check(policy.Reconcile(current, owned, active).Count == 0, "unchanged system produces no writes");
        foreach (var slot in AudioDefaultPolicy.Slots) current[slot] = slot.Flow == AudioFlow.Render ? "controller-out" : "controller-in";
        var changes = policy.Reconcile(current, owned, active);
        Check(changes.Count == 6 && changes.All(c => c.Target == original[c.Slot]), "all six render/capture roles retain their distinct original devices");
        var multimedia = new AudioSlot(AudioFlow.Render, AudioRole.Multimedia);
        current[multimedia] = "new-headphones"; active.Add("new-headphones");
        Check(policy.Reconcile(current, owned, active).All(c => c.Slot != multimedia), "a user headphone change is left untouched");
        current[multimedia] = "controller-out";
        Check(policy.Reconcile(current, owned, active).Single(c => c.Slot == multimedia).Target == "new-headphones", "later virtual takeover restores the user's latest headphone choice");
        var capture = new AudioSlot(AudioFlow.Capture, AudioRole.Communications);
        active.Remove(original[capture]!);
        Check(policy.Reconcile(current, owned, active).All(c => c.Slot != capture), "unplugged microphones are never restored");
        current[capture] = null;
        Check(policy.Reconcile(current, owned, active).All(c => c.Slot != capture), "missing default is not replaced with an arbitrary device");
        current[multimedia] = "another-dualsense"; active.Add("another-dualsense");
        Check(policy.Reconcile(current, owned, active).All(c => c.Slot != multimedia), "another software's or physical DualSense is not an owned endpoint");
        var noDefaults = AudioDefaultPolicy.Slots.ToDictionary(s => s, _ => (string?)null);
        Check(new AudioDefaultPolicy(noDefaults).Reconcile(current, owned, active).Count == 0, "a session with no original device cannot invent a fallback");
        var alreadyVirtual = AudioDefaultPolicy.Slots.ToDictionary(s => s, _ => (string?)"controller-out");
        Check(new AudioDefaultPolicy(alreadyVirtual).Reconcile(current, owned, active).Count == 0, "an already wrong virtual default is not restored onto itself");
        current = new(original);
        Check(policy.Reconcile(current, owned, active).Count == 0, "disconnect with valid physical defaults causes no extra switching");
        var pendingPolicy = new AudioDefaultPolicy(original);
        current[multimedia] = "still-enumerating";
        pendingPolicy.Reconcile(current, owned, active);
        current[multimedia] = "controller-out";
        Check(pendingPolicy.Reconcile(current, owned, active).Single(c => c.Slot == multimedia).Target == original[multimedia],
            "an unclassified new default cannot overwrite the remembered physical device");

        CheckStartupRecovery(Check);
        var cancelled = new CancellationToken(true);
        Check(AudioProtection.StartupIssueAsync(Task.FromCanceled(cancelled), default).GetAwaiter().GetResult()?.Contains("音频设备检查超时") == true,
            "an internal enumeration timeout degrades audio protection without aborting game output");
        Check(AudioProtection.StartupIssueAsync(Task.CompletedTask, default).GetAwaiter().GetResult() is null,
            "successful initialization has no audio warning");
        bool callerCancelled = false;
        try { AudioProtection.StartupIssueAsync(Task.FromCanceled(cancelled), cancelled).GetAwaiter().GetResult(); }
        catch (OperationCanceledException e) when (e.CancellationToken == cancelled) { callerCancelled = true; }
        Check(callerCancelled, "a cancelled physical session remains cancelled even if audio detection also timed out");

        var physical = new ControllerIdentity("physical-hid", Guid.NewGuid(), "physical");
        var virtualPad = new ControllerIdentity("virtual-hid", Guid.NewGuid(), "virtual");
        var ambiguous = new ControllerIdentity("another-virtual-hid", Guid.NewGuid(), "virtual");
        Task<DeviceNode> Resolve(string node, CancellationToken _) => Task.FromResult<DeviceNode>(node switch {
            "physical" => new("usb", "HidUsb"), "usb" => new(null, "USBXHCI"),
            "virtual" => new("hub", "HidUsb"), "hub" => new("host", "USBHUB3"),
            "host" => new(null, "USBIP2_UDE"), "loop" => new("loop", null), _ => default });
        Guid Select(ControllerIdentity[] before, params ControllerIdentity[] after) =>
            AudioProtection.FindVirtualContainerAsync(before, after, Resolve, default).GetAwaiter().GetResult();
        Check(Select([], physical) == Guid.Empty, "a physical DualSense arriving first is never adopted");
        Check(Select([], physical, virtualPad) == virtualPad.Container, "only the USBIP descendant owns the audio endpoints");
        Check(Select([virtualPad], virtualPad, virtualPad with { Id = "new-interface" }) == Guid.Empty,
            "a preexisting container remains excluded when another interface appears");
        Check(Select([], virtualPad with { InstanceId = null }) == Guid.Empty &&
            Select([], virtualPad with { InstanceId = "loop" }) == Guid.Empty, "unknown and cyclic device ancestry cannot claim audio");
        bool refused = false;
        try { Select([], virtualPad, ambiguous); } catch (IOException) { refused = true; }
        Check(refused, "two new virtual containers are ambiguous and cannot be restored automatically");
        var candidate = Select([], physical, virtualPad);
        Check(AudioProtection.ConfirmContainer(candidate, Select([], virtualPad)) == candidate, "stable USBIP ownership across device updates");
        foreach (var changed in new[] { Select([], ambiguous), Guid.Empty }) {
            refused = false;
            try { AudioProtection.ConfirmContainer(candidate, changed); } catch (IOException) { refused = true; }
            Check(refused, "a changed or lost virtual device cannot claim audio after delayed enumeration");
        }
        var attempt = new ConnectionAttempt { Stage = "读取手柄服务" };
        Check(attempt.Describe(new IOException("DeviceUnreachable")).Contains("读取手柄服务：DeviceUnreachable"), "connection failure retains its precise stage and native reason");
        Check(attempt.Describe(new TimeoutException()).Contains("超时"), "native timeouts have actionable wording");
        Check(attempt.Describe(new UnauthorizedAccessException()).Contains("Windows 拒绝访问"), "access denial is distinct from a radio timeout");
        Check(attempt.Describe(new OperationCanceledException()).Contains("超时"), "an internal deadline is explained; caller cancellation is handled before formatting");
        Check(!ConnectionAttempt.CanUseAdvertisement(123, -127, false), "Windows out-of-range cached advertisements never start a connection");
        Check(!ConnectionAttempt.CanUseAdvertisement(0, -40, false), "a missing peer address cannot be opened");
        Check(!ConnectionAttempt.CanUseAdvertisement(123, -40, true), "anonymous advertisement cannot be addressed");
        Check(ConnectionAttempt.CanUseAdvertisement(123, -110, false), "weak but real advertisements are retained without an arbitrary signal cutoff");
        return passed;
    }

    private static void CheckStartupRecovery(Action<bool, string> check)
    {
        var snapshot = AudioDefaultPolicy.Slots.ToDictionary(s => s, s =>
            (string?)(s.Flow == AudioFlow.Render ? "speaker" : s.Role == AudioRole.Communications ? "usb-mic" : "built-in"));
        var defaults = new Dictionary<AudioSlot, string?>(snapshot);
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "pad-out", "pad-in" };
        var active = new HashSet<string>(owned, StringComparer.OrdinalIgnoreCase) { "speaker", "built-in", "usb-mic", "headphones" };
        var monitor = new AudioDefaultPolicy(snapshot);
        AudioRecovery Sample(int ms, bool render = true, bool capture = true) =>
            monitor.Observe(defaults, owned, active, render, capture, TimeSpan.FromMilliseconds(ms));
        void Set(AudioFlow flow, string? id) {
            foreach (var slot in AudioDefaultPolicy.Slots.Where(s => s.Flow == flow)) defaults[slot] = id;
        }

        check(!Sample(0, render: false).OutputStable, "a microphone alone does not make playback ready");
        Set(AudioFlow.Render, "pad-out");
        check(Sample(100).Changes.Count == 0 && !Sample(650).OutputStable,
            "coalesce the first two render claims while the USB microphone is registering");
        check(monitor.Reconcile(defaults, owned, active).Count == 3, "teardown bypasses the startup hold");
        Set(AudioFlow.Capture, "pad-in");
        var batch = Sample(900);
        check(batch.Changes.Count == 6 && batch.Changes.All(c => c.Target == snapshot[c.Slot]) &&
            !batch.OutputStable && !batch.CaptureConfirmed, "restore the complete burst together with distinct microphone roles");
        check(!Sample(2400).OutputStable, "a successful setter without a corresponding readback never satisfies readiness");
        defaults = new(snapshot);
        check(!Sample(2500).OutputStable && !Sample(3100).OutputStable, "a single correct default is not stable");
        Set(AudioFlow.Render, "pad-out");
        check(Sample(3400).Changes.Count == 3, "a second takeover after a good read is corrected immediately");
        defaults = new(snapshot);
        check(!Sample(3500).OutputStable && !Sample(4600).OutputStable && Sample(4900).OutputStable,
            "every takeover restarts the playback verification window");
        Set(AudioFlow.Render, "headphones");
        check(Sample(5100).Changes.Count == 0 && Sample(6500).OutputStable, "a stable manual destination is accepted");
        Set(AudioFlow.Render, "pad-out");
        var latest = Sample(6700);
        check(latest.Changes.Count == 3 && latest.Changes.All(c => c.Target == "headphones"),
            "a later claim respects newly chosen headphones");
        active.Remove("headphones");
        var unplugged = Sample(8000);
        check(!unplugged.OutputStable && unplugged.Changes.Count == 0, "never report restoration when the selected device vanished");
        Set(AudioFlow.Render, null);
        check(!Sample(9400).OutputStable && !Sample(11000).OutputStable, "missing playback defaults remain unresolved");

        defaults = new(snapshot);
        monitor = new(snapshot);
        Set(AudioFlow.Render, "pad-out");
        check(Sample(0).Changes.Count == 0 && Sample(1200).Changes.Count == 3, "the initial batch has a hard upper bound");
        monitor = new(snapshot);
        check(Sample(0, capture: false).Changes.Count == 3, "a missing capture endpoint never delays playback recovery");
        defaults = new(snapshot);
        Sample(100, capture: false);
        var outputOnly = Sample(1500, capture: false);
        check(outputOnly.OutputStable && !outputOnly.CaptureConfirmed, "microphone problems do not prevent playback confirmation");
        Set(AudioFlow.Render, "pad-out");
        check(Sample(1600).Changes.Count == 3, "no startup delay when an already connected controller later becomes default");

        monitor = new(snapshot);
        active.Add("headphones");
        Sample(0);
        Set(AudioFlow.Render, "headphones");
        check(Sample(400).Changes.Count == 0 && Sample(1300).Changes.Count == 0,
            "pending corrections are discarded if the user changes devices while the controller registers");
        Set(AudioFlow.Render, "pad-out");
        var later = Sample(1400);
        check(later.Changes.Count == 3 && later.Changes.All(c => c.Target == "headphones"),
            "a takeover after the initial burst restores the in-flight manual selection");
    }
}
