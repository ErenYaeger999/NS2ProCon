using NS2Pro.App.Services;
using NS2Pro.Core;

internal static class LocalStateChecks
{
    public static int Run()
    {
        int passed = 0;
        void Check(bool valid, string description) {
            if (!valid) throw new Exception("Local state: " + description);
            passed++;
        }
        static bool CannotSave(Action save) {
            try { save(); return false; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
        }

        using var temp = new TestDirectory();
        string log = Path.Combine(temp.Path, "session.log");
        File.WriteAllBytes(log, new byte[AppLog.MaxBytes - 4]);
        AppLog.Append(log, "手柄");
        Check(new FileInfo(log + ".previous").Length == AppLog.MaxBytes - 4 && File.ReadAllText(log).Trim() == "手柄",
            "UTF-8 log entries roll over before exceeding the byte budget");
        File.WriteAllBytes(log, new byte[AppLog.MaxBytes]);
        AppLog.Append(log, "next");
        Check(new FileInfo(log + ".previous").Length == AppLog.MaxBytes && Directory.GetFiles(temp.Path).Length == 2,
            "only the current and previous diagnostic logs survive repeated rollover");
        string file = Path.Combine(temp.Path, "settings.json");
        const string addressA = "02:00:00:00:00:0A", addressB = "02:00:00:00:00:0B";
        var initial = AppSettings.Load(file);
        Check(initial.LoadWarning is null && initial.ShouldShowConnectionGuide, "an absent file permits normal first-run persistence");
        initial.Deadzone = .2;
        initial.CloseToTray = true;
        initial.SaveAddress(addressA);
        var original = File.ReadAllBytes(file);
        AppSettings blocked;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) {
            blocked = AppSettings.Load(file);
        }
        blocked.HasSeenConnectionGuide = true;
        Check(blocked.LoadWarning is not null && CannotSave(blocked.Save) && File.ReadAllBytes(file).SequenceEqual(original),
            "a startup read lock released before first save cannot cause replacement by default settings");
        Check(CannotSave(() => blocked.RememberConnection(addressB, 0)) &&
            CannotSave(() => blocked.SaveCalibration(addressA, new(1, 0, 0))) && File.ReadAllBytes(file).SequenceEqual(original),
            "a background connection and calibration cannot bypass the failed-load guard");
        int reads = 0;
        var recovered = AppSettings.Load(file, path => ++reads < 3 ? throw new IOException("busy") : File.ReadAllText(path));
        Check(reads == 3 && recovered.LoadWarning is null && recovered.Deadzone == .2 && recovered.CloseToTray &&
            recovered.LastControllerAddress == addressA, "a transient read conflict recovers the original values on retry");
        reads = 0;
        var unavailable = AppSettings.Load(file, _ => { reads++; throw new IOException("busy"); });
        Check(reads == 3 && unavailable.LoadWarning is not null && CannotSave(unavailable.Save), "retry budget is bounded");
        var denied = AppSettings.Load(file, _ => throw new UnauthorizedAccessException());
        Check(denied.LoadWarning is not null && CannotSave(denied.Save), "permission failures keep the original file protected");

        foreach (string broken in new[] { "", "{", "null", "[]", """{"\ud834":false}""",
            """{"CloseToTray":true,"Deadzone":"bad","RumbleStrength":0.3}""" }) {
            File.WriteAllText(file, broken);
            var before = File.ReadAllBytes(file);
            var settings = AppSettings.Load(file);
            Check(settings.LoadWarning is not null && CannotSave(settings.Save) && File.ReadAllBytes(file).SequenceEqual(before),
                "a damaged document is retained byte-for-byte");
            if (broken.Contains("CloseToTray"))
                Check(settings.CloseToTray && settings.RumbleStrength == .3 && settings.Deadzone == .06,
                    "a single field with the wrong type does not discard valid fields");
        }
        File.WriteAllBytes(file, original);
        var active = AppSettings.Load(file);
        var target = active.GetAddressPreference();
        var replacing = new ControllerSearch(replaceController: true);
        Check(new ControllerSearch(false).BeginScan(target) == addressA && replacing.BeginScan(target) == "",
            "only a replacement search ignores the previously remembered address");
        using var dropped = new InputStreamSession();
        dropped.End("lost before first input", lost: true);
        replacing.EndAttempt(dropped.Snapshot);
        Check(!replacing.Reconnecting && replacing.BeginScan(active.GetAddressPreference()) == "" &&
            active.LastControllerAddress == addressA, "a link lost before input retries discovery without forgetting or locking onto A");
        active.SaveAddress(addressB);
        replacing.EndAttempt(dropped.Snapshot);
        Check(!replacing.Reconnecting && replacing.BeginScan(active.GetAddressPreference()) == addressB,
            "a manual address saved during the scan wins on retry even if the new pad never supplied a frame");
        active.RememberConnection(target.Address, target.Revision);
        var restored = AppSettings.Load(file);
        Check(restored.LastControllerAddress == addressB && restored.HasCompletedFirstConnection,
            "the first valid input for A does not overwrite B selected while searching");
        var discover = active.GetAddressPreference();
        var successful = new ControllerSearch(replaceController: true);
        Check(successful.BeginScan(discover) == "", "another replacement starts with the current address revision");
        using var working = new InputStreamSession();
        working.Record(InputReportSource.Native, System.Diagnostics.Stopwatch.GetTimestamp());
        active.RememberConnection(addressA, discover.Revision);
        working.End("disconnected after input", lost: true);
        successful.EndAttempt(working.Snapshot);
        Check(successful.Reconnecting && successful.BeginScan(active.GetAddressPreference()) == addressA &&
            AppSettings.Load(file).LastControllerAddress == addressA, "a successful replacement persists its address and reconnects to it");
        var bias = new MotionVector(.2, .1, .05);
        Parallel.Invoke(() => active.SaveAddress(addressB), () => active.SaveCalibration(addressA, bias),
            () => { active.Deadzone = .14; active.Save(); });
        restored = AppSettings.Load(file);
        Check(restored.MotionCalibration == new MotionCalibrationProfile(addressA, bias) &&
            restored.LastControllerAddress == addressB && restored.Deadzone == .14,
            "concurrent UI and background saves merge address, tuning and calibration updates");
        // Use a directory in place of the file to fail atomic replacement on any account.
        File.Delete(file);
        Directory.CreateDirectory(file);
        Check(CannotSave(() => active.SaveAddress(addressA)) && active.LastControllerAddress == addressB,
            "a failed explicit address save preserves the current target");
        Check(CannotSave(() => active.SaveCalibration(addressB, default)) && active.MotionCalibration == restored.MotionCalibration &&
            !Directory.EnumerateFiles(temp.Path, "*.tmp").Any(), "a failed calibration save does not update durable state or leak a temp file");

        string marker = Path.Combine(temp.Path, "restart.json");
        foreach (string badMarker in new[] { "", "{", "[]", "{}", """{"\ud834":false}""", """{"Boot":"abc"}""", """{"Boot":null}""" }) {
            File.WriteAllText(marker, badMarker);
            Check(!RebootRequirement.IsPending(marker) && !File.Exists(marker) &&
                RebootRequirement.LastWarning(marker) is not null && !RebootRequirement.IsPending(marker),
                "an invalid reboot marker allows driver rechecking instead of an endless reboot prompt");
            Check(Directory.EnumerateFiles(temp.Path, "*.invalid").Any(path => File.ReadAllText(path) == badMarker),
                "damaged marker is retained for troubleshooting");
        }
        RebootRequirement.Mark(marker);
        Check(RebootRequirement.IsPending(marker) && RebootRequirement.LastWarning(marker) is null,
            "successful install requires a reboot in the same boot session");
        File.WriteAllText(marker, """{"Boot":1}""");
        Check(!RebootRequirement.IsPending(marker) && !File.Exists(marker), "a later boot retires the old marker");
        return passed;
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("NS2Pro-local-state-");
        public string Path => folder.FullName;
        public void Dispose()
        {
            if (!folder.Name.StartsWith("NS2Pro-local-state-", StringComparison.Ordinal) ||
                !string.Equals(folder.Parent?.FullName, new DirectoryInfo(System.IO.Path.GetTempPath()).FullName.TrimEnd(
                    System.IO.Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected test cleanup directory");
            folder.Delete(recursive: true);
        }
    }
}
