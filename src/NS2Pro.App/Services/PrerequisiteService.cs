using NS2Pro.Core;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NS2Pro.App.Services;

public sealed record EnvironmentItem(string Name, bool Ready, string Detail, ConnectionRemedy Remedy = ConnectionRemedy.None);
public sealed record EnvironmentReport(EnvironmentItem System, EnvironmentItem Bluetooth, EnvironmentItem? Driver)
{
    internal bool CanConnect(ConnectionPresentation state) => System.Ready && Bluetooth.Ready &&
        (state.CanTryBackend && !state.NeedsBackendHelp || state.NeedsXboxDriver && Driver?.Ready == true);

    internal IEnumerable<EnvironmentItem> ItemsFor(ConnectionPresentation state)
    {
        yield return System;
        yield return Bluetooth;
        if (state.NeedsXboxDriver && Driver is not null) yield return Driver;
        if (state.Requested != GameOutputMode.Xbox)
            yield return new(state.Requested.Name(), state.Enhancement.Ready && !state.NeedsRecheck, state.BackendSummary);
    }

    internal string Summary(ConnectionPresentation state)
    {
        if (!System.Ready) return System.Detail;
        if (!Bluetooth.Ready) return Bluetooth.Detail;
        if (state.Fallback) return ConnectionPresentation.FallbackMessage;
        if (state.Info.Phase == ConnectionPhase.WaitingForInput) return "输入已暂停，正在等待手柄恢复";
        if (state.Connected) return "✓  手柄已连接 · " + state.OutputLabel;
        if (state.UsesBackend) {
            if (state.Enhancement.Busy) return state.Enhancement.Message;
            if (state.Enhancement.Ready && !state.NeedsBackendHelp) return "✓  蓝牙和 VIIPER 已就绪，连接时验证手柄";
            if (state.CanTryBackend && !state.NeedsBackendHelp) return "蓝牙已就绪，连接时将检查 " + state.OutputLabel;
            if (state.PlayStation && state.NeedsXboxDriver)
                return Driver?.Ready == true ? "DualSense 未就绪，重试失败时将使用 Xbox 360" : "DualSense 未就绪，也缺少可用的 Xbox 驱动";
            return state.BackendSummary;
        }
        return Driver?.Ready == true ? "✓  Windows、蓝牙和 Xbox 驱动均已就绪" : Driver?.Detail ?? "正在检查 Xbox 驱动…";
    }
}

public static partial class PrerequisiteService
{
    private static int installing;
    public static bool Installing => Volatile.Read(ref installing) != 0;
    private static string RestartFile => Path.Combine(AppSettings.DataDirectory, "vigem-restart.json");
    public static bool RestartRequired => RebootRequirement.IsPending(RestartFile);

    public static async Task<EnvironmentReport> CheckAsync(GameOutputMode mode, CancellationToken token = default)
    {
        var version = Environment.OSVersion.Version;
        var issue = SystemRequirements.GetIssue(version, RuntimeInformation.OSArchitecture);
        var system = new EnvironmentItem("Windows", issue is null, issue ?? $"Windows {(version.Build >= 22000 ? "11" : "10")} · x64 · {version.Build}");
        var bluetoothTask = CheckBluetoothAsync(token);
        // A native Nintendo session cannot fall back to XInput. Do not load
        // ViGEmClient, check its restart marker or require its driver here.
        if (mode == GameOutputMode.Switch2Pro) return new(system, await bluetoothTask, null);
        var driverTask = CheckCommonDriverAsync(token);
        await Task.WhenAll(bluetoothTask, driverTask);
        return new(system, await bluetoothTask, await driverTask);
    }

    public static async Task<EnvironmentItem> CheckCommonDriverAsync(CancellationToken token = default)
    {
        if (Installing) return new("Xbox 驱动", false, "官方驱动正在安装，请等待完成。");
        if (RestartRequired) return new("Xbox 驱动", false, "驱动安装已完成，请重启电脑后连接，无需重复安装。", ConnectionRemedy.Restart);
        string warning = RebootRequirement.LastWarning(RestartFile) is { } note ? note + " " : "";
        try {
            await AsyncDeadline.WaitAsync(Task.Run(() => { VirtualGamepad.EnsureDriverAvailable(); return true; }), TimeSpan.FromSeconds(8), token);
            return new("Xbox 驱动", true, warning + "ViGEmBus 已就绪");
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (MissingDriverException error) { return new("Xbox 驱动", false, warning + error.Message, ConnectionRemedy.Driver); }
        catch (DllNotFoundException) { return new("Xbox 驱动", false, "程序文件不完整，请重新运行完整安装包。", ConnectionRemedy.Diagnostics); }
        catch (Exception error) { return new("Xbox 驱动", false, warning + error.Message, ConnectionRemedy.Diagnostics); }
    }
    private static async Task<EnvironmentItem> CheckBluetoothAsync(CancellationToken token)
    {
        try {
            var detail = await ControllerService.CheckBluetoothAsync(token: token);
            return new("蓝牙", true, detail);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) { return new("蓝牙", false, error is TimeoutException ? "蓝牙检查超时，请稍后重新检查。" : error.Message, ConnectionRemedy.Bluetooth); }
    }

    public static async Task<string> InstallDriverAsync()
    {
        if (AppSettings.IsPreview) return "引导预览不会安装驱动，请正常打开应用或运行安装包。";
        if (Interlocked.CompareExchange(ref installing, 1, 0) != 0) return "驱动正在安装，请等待完成。";
        try {
        if (RestartRequired) return "驱动已安装，需要重启电脑后再连接，无需重复安装。";
        // Only run the immutable, bundled vendor installer after checking its pinned digest.
        var folder = Path.Combine(AppContext.BaseDirectory, "Prerequisites");
        await using var manifestStream = typeof(PrerequisiteService).Assembly.GetManifestResourceStream("NS2Pro.App.Prerequisites.json")
            ?? throw new InvalidDataException($"驱动清单缺失，请重新安装{AppIdentity.DisplayName}。");
        var manifest = await JsonSerializer.DeserializeAsync(manifestStream, ManifestJsonContext.Default.PrerequisiteFileArray)
            ?? throw new InvalidDataException($"驱动清单缺失，请重新安装{AppIdentity.DisplayName}。");
        var driver = manifest.Single(x => x.Id == "vigembus");
        if (Path.GetFileName(driver.File) != driver.File) throw new InvalidDataException("驱动文件名无效。");
        var installer = Path.Combine(folder, driver.File);
        string hash;
        await using (var installerStream = File.OpenRead(installer)) hash = Convert.ToHexString(await SHA256.HashDataAsync(installerStream));
        if (!hash.Equals(driver.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("驱动安装文件校验失败，请重新下载安装包。");
        using var process = Process.Start(new ProcessStartInfo(installer, "/norestart") { UseShellExecute = true, Verb = "runas" })
            ?? throw new InvalidOperationException("无法启动驱动安装程序。");
        await process.WaitForExitAsync();
        if (process.ExitCode is 3010 or 1641) RebootRequirement.Mark(RestartFile);
        return process.ExitCode switch {
            0 => "驱动安装已完成，请重新检查环境。",
            3010 or 1641 => "驱动已安装，需要重启电脑后再连接手柄。",
            _ => $"驱动安装未完成（{process.ExitCode}）。可重新运行完整安装包，或联系作者。"
        };
        } finally { Volatile.Write(ref installing, 0); }
    }

    private sealed record PrerequisiteFile(string Id, string File, string Sha256);

    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(PrerequisiteFile[]))]
    private sealed partial class ManifestJsonContext : JsonSerializerContext { }
}
