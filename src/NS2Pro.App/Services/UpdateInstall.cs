using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace NS2Pro.App.Services;

internal enum UpdateScope { User, Machine, Portable }

[SupportedOSPlatform("windows")]
internal static class UpdateInstall
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{C9638C50-B604-4185-A798-2B034C74847D}_is1";

    internal static UpdateScope Scope(string folder)
    {
        static bool Registered(RegistryKey hive, string folder)
        {
            using var key = hive.OpenSubKey(UninstallKey);
            return key?.GetValue("InstallLocation") is string path && Path.IsPathFullyQualified(path) &&
                string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), folder, StringComparison.OrdinalIgnoreCase);
        }
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (Registered(Registry.CurrentUser, folder)) return UpdateScope.User;
        if (Registered(Registry.LocalMachine, folder)) return UpdateScope.Machine;
        if (Directory.EnumerateFiles(folder, "unins*.dat").Any() || !File.Exists(Path.Combine(folder, "release-manifest.json")))
            throw new InvalidDataException("未能确认安装位置，请从发布页下载完整安装包。");
        // Fail before closing a portable client running from read-only media.
        using (File.Open(Path.Combine(folder, $".ns2pro-{Guid.NewGuid():N}.tmp"), new FileStreamOptions {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.DeleteOnClose
        })) { }
        return UpdateScope.Portable;
    }

    internal static ProcessStartInfo Command(string setup, string folder, UpdateScope scope, string request, int parent)
    {
        var info = new ProcessStartInfo(setup) {
            UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(setup)!
        };
        foreach (string arg in new[] { "/SP-", "/SILENT", "/NORESTART", "/NORESTARTAPPLICATIONS",
            scope == UpdateScope.Machine ? "/ALLUSERS" : "/CURRENTUSER",
            "/NS2UPDATE=" + request, "/NS2PID=" + parent }) info.ArgumentList.Add(arg);
        if (scope == UpdateScope.Portable) {
            info.ArgumentList.Add("/NS2PORTABLE=1");
            info.ArgumentList.Add("/DIR=" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        }
        return info;
    }

    // Setup acknowledges initialization after UAC, then waits for our process to finish.
    // A declined prompt or failed launch leaves the running controller session intact.
    internal static async Task StartAsync(VerifiedInstaller installer)
    {
        installer.CheckVersion();
        var folder = AppContext.BaseDirectory;
        string request = Guid.NewGuid().ToString("N");
        var info = Command(installer.Path, folder, Scope(folder), request, Environment.ProcessId);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\NS2Pro.Update." + request);
        using var setup = Process.Start(info) ?? throw new InvalidOperationException("无法启动更新安装程序。");
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromMinutes(3)) {
            if (ready.WaitOne(0)) return;
            if (setup.HasExited) throw new InvalidOperationException("安装已取消或无法启动，原版本可以继续使用。");
            await Task.Delay(100).ConfigureAwait(false);
        }
        throw new TimeoutException("等待安装程序确认超时，请关闭安装程序后重试。");
    }
}
