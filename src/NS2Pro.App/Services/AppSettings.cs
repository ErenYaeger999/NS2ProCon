using NS2Pro.Core;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NS2Pro.App.Services;

public enum GameOutputMode { Xbox, DualSenseExperimental, Switch2Pro }

// The generated JSON reader uses constructor defaults for fields missing in older profiles.
public sealed record ScreenshotOptions(
    bool Enabled = true,
    bool WholeMonitor = false,
    bool NintendoPassthrough = false,
    bool Sound = false,
    bool Vibration = true,
    string Folder = "")
{
    public bool AppliesTo(GameOutputMode output) =>
        Enabled && (output != GameOutputMode.Switch2Pro || !NintendoPassthrough);
}

internal static class GameOutputNames
{
    internal static string LayoutName(this GameOutputMode mode, ButtonLayout layout) =>
        mode == GameOutputMode.Switch2Pro || layout == ButtonLayout.Labels ? "Nintendo" :
        mode == GameOutputMode.DualSenseExperimental ? "PlayStation" : "Xbox";

    internal static string Name(this GameOutputMode mode) => mode switch {
        GameOutputMode.Switch2Pro => "Nintendo Switch 2 Pro",
        GameOutputMode.DualSenseExperimental => "PlayStation DualSense",
        _ => "Xbox 360"
    };
}

public sealed partial class AppSettings
{
    // Nest the generated context so only AppSettings can write the private macro setters.
    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, WriteIndented = true)]
    [JsonSerializable(typeof(AppSettings))]
    private sealed partial class SettingsJsonContext : JsonSerializerContext { }

    // Capture under stateGate, then release it before disk I/O. The BLE input path can
    // keep reading layout and deadzone while another thread saves a calibration.
    private readonly object stateGate = new(), saveGate = new();
    private string? storagePath;
    private long addressRevision;
    internal string? LoadWarning { get; private set; }
    public static bool IsPreview => Environment.GetCommandLineArgs().Contains("--preview-onboarding", StringComparer.Ordinal);
    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NS2Pro", IsPreview ? "Preview" : "");
    public static string FilePath => Path.Combine(DataDirectory, "settings.json");
    public ButtonLayout Layout { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = ButtonLayout.Labels;
    public double Deadzone { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = .06;
    public RearButtonMapping RearButtons {
        get { lock (stateGate) return field; }
        set {
            lock (stateGate) {
                field = value.Normalized();
                if (field.GL != RearButtonTarget.None) MacroGL = null;
                if (field.GR != RearButtonTarget.None) MacroGR = null;
            }
        }
    }
    [JsonInclude]
    public RearMacro? MacroGL { get { lock (stateGate) return field; } private set { lock (stateGate) field = value; } }
    [JsonInclude]
    public RearMacro? MacroGR { get { lock (stateGate) return field; } private set { lock (stateGate) field = value; } }
    public void SetRearMacro(bool left, RearMacro? macro)
    {
        var validated = macro?.ValidatedCopy();
        if (macro is not null && validated is null) throw new ArgumentException("宏的按键或时间超出范围。", nameof(macro));
        lock (stateGate) {
            if (validated is not null) RearButtons = left ? RearButtons with { GL = RearButtonTarget.None } :
                RearButtons with { GR = RearButtonTarget.None };
            if (left) MacroGL = validated;
            else MacroGR = validated;
        }
    }
    public string Theme { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = "Light";
    public bool CloseToTray { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } }
    public bool AutoStartConnection { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } }
    public bool HighReportRate { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } }
    public ScreenshotOptions Screenshots { get { lock (stateGate) return field; } set { lock (stateGate) field = value ?? new(); } } = new();
    public TouchpadAction TouchpadC {
        get { lock (stateGate) return field; }
        set { lock (stateGate) field = Enum.IsDefined(value) ? value : TouchpadAction.Click; }
    } = TouchpadAction.Click;
    public bool RumbleEnabled { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = true;
    public double RumbleStrength { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = .65;
    public int ViiperPort { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = 3242;
    public bool ManageHapticBackend { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = true;
    public GameOutputMode RequestedOutput { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } }
    public ButtonLayout PlayStationLayout { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = ButtonLayout.Positions;
    public bool SwitchMotionEnabled { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = true;
    public bool DualSenseMotionEnabled { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = true;
    public MotionCalibrationProfile? MotionCalibration { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } }
    public ControllerGrip Grip { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } }
    public string JoyLeftAddress { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = "";
    public string JoyRightAddress { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } } = "";
    public MotionCalibrationProfile? JoyPairCalibration { get; set; }

    public string LastControllerAddress {
        get { lock (stateGate) return field; }
        set { lock (stateGate) { field = value; addressRevision++; } }
    } = "";
    public bool HasCompletedFirstConnection { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } }
    public bool HasSeenConnectionGuide { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } }
    public int ConnectionNoticeDismissCount { get { lock (stateGate) return field; } set { lock (stateGate) field = value; } }
    internal ButtonLayout LayoutFor(GameOutputMode mode) => mode switch {
        GameOutputMode.Switch2Pro => ButtonLayout.Labels,
        GameOutputMode.DualSenseExperimental => PlayStationLayout,
        _ => Layout
    };

    internal bool MotionEnabled(GameOutputMode mode) => mode switch {
        GameOutputMode.Switch2Pro => SwitchMotionEnabled,
        GameOutputMode.DualSenseExperimental => DualSenseMotionEnabled,
        _ => false
    };
    internal bool ShouldShowConnectionGuide => !HasSeenConnectionGuide && !HasCompletedFirstConnection;
    internal bool ShouldShowConnectionNotice => ConnectionNoticeDismissCount < 3;

    internal void DismissConnectionNotice() => ConnectionNoticeDismissCount = Math.Clamp(ConnectionNoticeDismissCount, 0, 3) + (ShouldShowConnectionNotice ? 1 : 0);

    public void Normalize()
    {
        lock (stateGate) {
            MacroGL = RearButtons.GL == RearButtonTarget.None ? MacroGL?.ValidatedCopy() : null;
            MacroGR = RearButtons.GR == RearButtonTarget.None ? MacroGR?.ValidatedCopy() : null;
        }
        HasSeenConnectionGuide |= HasCompletedFirstConnection;
        ConnectionNoticeDismissCount = Math.Clamp(ConnectionNoticeDismissCount, 0, 3);
        if (!Enum.IsDefined(Layout)) Layout = ButtonLayout.Labels;
        if (!Enum.IsDefined(PlayStationLayout)) PlayStationLayout = ButtonLayout.Positions;
        if (!Enum.IsDefined(RequestedOutput)) RequestedOutput = GameOutputMode.Xbox;
        Deadzone = double.IsFinite(Deadzone) ? Math.Clamp(Deadzone, 0, .3) : .06;
        RumbleStrength = double.IsFinite(RumbleStrength) ? Math.Clamp(RumbleStrength, 0, 1) : .65;
        ViiperPort = Math.Clamp(ViiperPort, 1024, 65535);
        if (!Enum.IsDefined(Grip)) Grip = ControllerGrip.Pro;
        LastControllerAddress = NormalizeAddress(LastControllerAddress);
        JoyLeftAddress = NormalizeAddress(JoyLeftAddress);
        JoyRightAddress = NormalizeAddress(JoyRightAddress);
        if (JoyLeftAddress == JoyRightAddress) JoyRightAddress = "";
        MotionCalibration = ValidProfile(MotionCalibration);
        JoyPairCalibration = ValidProfile(JoyPairCalibration);
    }

    private static string NormalizeAddress(string? value)
    {
        var address = (value ?? "").Trim().ToUpperInvariant();
        return System.Text.RegularExpressions.Regex.IsMatch(address, "^([0-9A-F]{2}:){5}[0-9A-F]{2}$") ? address : "";
    }

    private static MotionCalibrationProfile? ValidProfile(MotionCalibrationProfile? calibration)
    {
        var address = NormalizeAddress(calibration?.Address);
        return address.Length > 0 && calibration is not null && MotionProtocol.ValidCalibration(calibration.Bias)
            ? calibration with { Address = address } : null;
    }

    public static AppSettings Load() => Load(FilePath);

    internal static AppSettings Load(string path, Func<string, string>? read = null)
    {
        read ??= File.ReadAllText;
        for (int attempt = 0; ; attempt++) {
            try {
                var settings = FromJson(read(path));
                settings.storagePath = path;
                return settings;
            } catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) {
                return new() { storagePath = path };
            } catch (IOException) when (attempt < 2) {
                Thread.Sleep(25 * (attempt + 1));
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                return new() { storagePath = path,
                    LoadWarning = "无法读取 settings.json，已保留原文件。本次更改不会保存，请检查文件权限或关闭占用它的程序后重新打开应用。" };
            } catch (Exception error) when (error is JsonException or InvalidOperationException) {
                // JsonElement also throws InvalidOperationException for broken UTF-16 escapes.
                return new() { storagePath = path, LoadWarning = DamagedFile };
            }
        }
    }

    private const string DamagedFile = "settings.json 格式异常，已保留原文件。本次更改不会保存，请退出应用，修复或移走设置文件后重新打开。";

    internal static AppSettings FromJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return new() { LoadWarning = DamagedFile };
        AppSettings settings;
        var context = SettingsJsonContext.Default;
        try { settings = root.Deserialize(context.AppSettings)!; }
        catch (JsonException) {
            // Salvage readable fields without silently rewriting the source document.
            settings = new() { LoadWarning = DamagedFile };
            foreach (var property in context.AppSettings.Properties) {
                if (property.Set is null || !root.TryGetProperty(property.Name, out var value)) continue;
                try { property.Set(settings, value.Deserialize(property.PropertyType, context)); }
                catch (JsonException) { }
            }
        }
        // Only the preference survives migration. Connection attempts own the effective mode.
        bool legacyEnhanced = root.TryGetProperty("OutputMode", out var mode) && mode.ValueKind == JsonValueKind.Number &&
            mode.TryGetInt32(out int output) && output == (int)GameOutputMode.DualSenseExperimental;
        if (!root.TryGetProperty(nameof(RequestedOutput), out _) &&
            (legacyEnhanced || root.TryGetProperty("PreferNativeHaptics", out var preferred) && preferred.ValueKind == JsonValueKind.True))
            settings.RequestedOutput = GameOutputMode.DualSenseExperimental;
        if (!root.TryGetProperty(nameof(PlayStationLayout), out _) && root.TryGetProperty(nameof(Layout), out _))
            settings.PlayStationLayout = settings.Layout;
        // Existing enhanced-mode users configured an external backend in 0.7.0.
        if (!root.TryGetProperty(nameof(ManageHapticBackend), out _) && legacyEnhanced)
            settings.ManageHapticBackend = false;
        // An existing settings file predates the seen flag: its user has already opened the app.
        if (!root.TryGetProperty(nameof(HasSeenConnectionGuide), out _))
            settings.HasSeenConnectionGuide = true;
        settings.Normalize();
        return settings;
    }

    internal (string Address, long Revision) GetAddressPreference()
    {
        lock (stateGate) return (LastControllerAddress, addressRevision);
    }

    internal (ButtonLayout Layout, double Deadzone, RearButtonMapping Rear) GetInputSettings(GameOutputMode? mode = null)
    {
        lock (stateGate) return (LayoutFor(mode ?? RequestedOutput), Deadzone, RearButtons);
    }

    internal (ButtonLayout Layout, double Deadzone, RearButtonMapping Rear, RearMacro? GL, RearMacro? GR) GetProSettings(GameOutputMode mode)
    {
        lock (stateGate) return (LayoutFor(mode), Deadzone, RearButtons, MacroGL, MacroGR);
    }

    internal void RememberConnection(string mac, long revision)
    {
        lock (stateGate) {
            if (addressRevision == revision) LastControllerAddress = mac;
            HasCompletedFirstConnection = true;
        }
        Save();
    }

    internal void SaveAddress(string address) => Persist(copy => copy.LastControllerAddress = address);

    internal void RememberJoyCons(string right, string left)
    {
        lock (stateGate) {
            JoyLeftAddress = left;
            JoyRightAddress = right;
            HasCompletedFirstConnection = true;
        }
        Save();
    }

    internal MotionCalibrationProfile? CalibrationFor(ControllerGrip grip)
    {
        lock (stateGate) return grip switch {
            ControllerGrip.JoyPair => JoyPairCalibration,
            _ => MotionCalibration
        };
    }

    internal void SaveCalibration(string mac, MotionVector bias, ControllerGrip grip = ControllerGrip.Pro) =>
        Persist(copy => {
            var profile = new MotionCalibrationProfile(mac, bias);
            switch (grip) {
                case ControllerGrip.JoyPair: copy.JoyPairCalibration = profile; break;
                default: copy.MotionCalibration = profile; break;
            }
        });

    public void Save() => Persist(null);

    private void Persist(Action<AppSettings>? change)
    {
        lock (saveGate) {
            if (LoadWarning is not null) throw new IOException(LoadWarning);
            // All persisted values are scalars, strings or immutable records.
            AppSettings snapshot;
            lock (stateGate) snapshot = (AppSettings)MemberwiseClone();
            change?.Invoke(snapshot);
            AtomicFile.Write(storagePath ?? FilePath, JsonSerializer.Serialize(snapshot, SettingsJsonContext.Default.AppSettings));
            // Do not let an unsuccessful save appear in the next session as a saved calibration.
            if (change is not null) lock (stateGate) change(this);
        }
    }
}

internal static class AtomicFile
{
    public static void Write(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(temporary, contents);
            File.Move(temporary, path, true);
        } finally {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

public static class AppLog
{
    private static readonly object Gate = new();
    internal const int MaxBytes = 2_000_000;
    private const int MaxEntryChars = 8192;
    public static string FilePath => Path.Combine(AppSettings.DataDirectory, "session.log");
    public static event Action<string>? LineWritten;
    public static void Write(string level, string text)
    {
        var line = $"{DateTimeOffset.Now:HH:mm:ss}  {level.ToUpperInvariant(),-5}  {text}";
        if (line.Length > MaxEntryChars) line = line[..MaxEntryChars] + "…";
        lock (Gate) {
            try {
                Directory.CreateDirectory(AppSettings.DataDirectory);
                Append(FilePath, line);
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        LineWritten?.Invoke(line);
    }

    internal static void Append(string path, string line)
    {
        string entry = line + Environment.NewLine;
        if (File.Exists(path) && new FileInfo(path).Length + System.Text.Encoding.UTF8.GetByteCount(entry) > MaxBytes)
            File.Move(path, path + ".previous", true);
        File.AppendAllText(path, entry);
    }
}
