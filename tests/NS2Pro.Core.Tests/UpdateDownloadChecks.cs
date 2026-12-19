using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NS2Pro.App.Services;

internal static class UpdateDownloadChecks
{
    internal static async Task<int> RunAsync()
    {
        int count = 0;
        void Check(bool valid, string message)
        {
            if (!valid) throw new Exception("Update download: " + message);
            count++;
        }

        const string root = "https://github.com/ErenYaeger999/NS2ProCon/releases/download/v1.2.0/";
        const string name = "NS2Pro-1.2.0-win-x64-setup.exe";
        var current = new Version(1, 1, 0);
        var data = Encoding.UTF8.GetBytes("fixture for digest verification");
        string hash = Convert.ToHexStringLower(SHA256.HashData(data));
        object Asset(string? digest, long? bytes = null, string url = root + name, string state = "uploaded") =>
            new { name, state, browser_download_url = url, digest, size = bytes ?? data.Length };
        UpdateCheckResult Parse(params object[] assets) => UpdateService.Parse(JsonSerializer.Serialize(new {
            tag_name = "v1.2.0", prerelease = false, draft = false, assets }), current);
        var good = Asset("sha256:" + hash);
        var release = Parse(new { name = "unrelated.exe" }, good);
        Check(!release.InvalidAsset && release.Bytes == data.Length && release.Digest == hash, "only the exact tag and x64 setup are used");
        foreach (var bad in new[] { Parse(), Parse(good, good), Parse(Asset("sha1:" + hash)), Parse(Asset("sha256:00")),
            Parse(Asset(null, 0)), Parse(Asset(null, 201 * 1024 * 1024)), Parse(Asset(null, url: "https://example.com/" + name)),
            Parse(Asset(null, state: "open")), Parse(Asset(null, url: root + name + "?param=X")) })
            Check(bad.InvalidAsset, "missing, duplicate, oversized or substituted asset is rejected");

        var cache = Directory.CreateTempSubdirectory("NS2Pro-test-update-");
        using var handler = new AssetHandler();
        using var client = new HttpClient(handler);
        var service = new UpdateService(client);
        static HttpResponseMessage Bytes(byte[] value) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(value) };
        static HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(url) } };
        async Task RejectAsync(UpdateCheckResult result, string message, CancellationToken token = default)
        {
            try {
                using var bad = await service.DownloadAsync(result, current, cache.FullName, null, token);
                throw new Exception("Unexpected update success: " + message);
            } catch (Exception e) when (e is InvalidDataException or OperationCanceledException or HttpRequestException) {
                Check(!cache.EnumerateFiles().Any(), message);
            }
        }

        try {
            const string host = "https://release-assets.githubusercontent.com/example?signature=temporary";
            handler.Reply = url => url switch {
                root + name => Redirect(host), host => Bytes(data), _ => throw new Exception("Unexpected URL")
            };
            using (var ready = await service.DownloadAsync(release, current, cache.FullName, null, default)) {
                Check(File.ReadAllBytes(ready.Path).SequenceEqual(data), "the verified file contains the downloaded bytes");
                if (OperatingSystem.IsWindows()) {
                    try { File.WriteAllText(ready.Path, "changed"); throw new Exception("Installer was writable"); }
                    catch (IOException) { count++; }
                }
                try { ready.CheckVersion(); throw new Exception("Wrong product accepted"); }
                catch (InvalidDataException) { count++; }
            }
            Check(handler.Calls == 2 && !cache.EnumerateFiles().Any(), "REST digest requires no additional downloads");
            await RejectAsync(release with { Tag = "v1.1.0" }, "downgrade");
            await RejectAsync(release with { LatestVersion = "../1.2.0" }, "untrusted version");
            await RejectAsync(release with { Tag = "v1.2.0/path" }, "untrusted tag");
            await RejectAsync(Parse(), "missing asset");
            await RejectAsync(release, "cancelled before downloading", new CancellationToken(true));
            Check(handler.Calls == 2, "invalid or cancelled updates send no requests");
            foreach (string url in new[] { "https://example.com/setup", "http://release-assets.githubusercontent.com/file",
                "https://user@objects.githubusercontent.com/file", "https://release-assets.githubusercontent.com:444/file",
                "https://release-assets.githubusercontent.com.invalid/file", "https://github.com/other/project" }) {
                handler.Reply = _ => Redirect(url);
                int before = handler.Calls;
                await RejectAsync(release, "untrusted redirect");
                Check(handler.Calls == before + 1, "denied URL was never fetched");
            }
            handler.Reply = _ => Redirect(host);
            await RejectAsync(release, "redirect loop");
            handler.Reply = _ => Bytes(data[..^1]);
            await RejectAsync(release, "truncated package");
            handler.Reply = _ => Bytes(new byte[data.Length]);
            await RejectAsync(release, "digest mismatch");
            handler.Reply = _ => new(HttpStatusCode.PartialContent);
            await RejectAsync(release, "partial response");
            var fallback = UpdateService.ParseReleaseLocation(new Uri("https://github.com/ErenYaeger999/NS2ProCon/releases/tag/v1.2.0"), current);
            string sums = $"\uFEFF{hash}  other.zip\r\n{hash}  {name}\r\n";
            handler.Reply = url => url == root + "SHA256SUMS.txt" ? Bytes(Encoding.UTF8.GetBytes(sums)) : Bytes(data);
            using (var ready = await service.DownloadAsync(fallback, current, cache.FullName, null, default))
                Check(File.Exists(ready.Path), "official Release redirect uses exact SHA256SUMS entry");
            foreach (string invalid in new[] { sums + sums, $"{hash}  ../{name}", $"{hash}  {name}.old", new string('a', 20000) }) {
                handler.Reply = _ => Bytes(Encoding.UTF8.GetBytes(invalid));
                int before = handler.Calls;
                await RejectAsync(fallback, "invalid checksums");
                Check(handler.Calls == before + 1, "invalid checksums prevent setup download");
            }
            if (OperatingSystem.IsWindows()) {
                string path = Path.Combine(cache.FullName, "便携版 App");
                var portable = UpdateInstall.Command("setup.exe", path, UpdateScope.Portable, "id", 42).ArgumentList;
                Check(portable.Contains("/CURRENTUSER") && portable.Contains("/DIR=" + path) && portable.Contains("/NS2PORTABLE=1"),
                    "portable update keeps original directory in a single argument");
                var machine = UpdateInstall.Command("setup.exe", path, UpdateScope.Machine, "id", 42).ArgumentList;
                Check(machine.Contains("/ALLUSERS") && !machine.Any(arg => arg.StartsWith("/DIR")) && machine.Contains("/NORESTART"),
                    "installed update reuses its registered directory without rebooting Windows");
            }
            var unrelated = Path.Combine(cache.FullName, "NS2Pro-1.2.0.exe");
            File.WriteAllBytes(unrelated, data);
            var leftover = Path.Combine(cache.FullName, $"NS2Pro-{Guid.NewGuid():N}.exe");
            File.WriteAllBytes(leftover, data);
            VerifiedInstaller.CleanCache(cache.FullName);
            Check(!File.Exists(leftover) && File.Exists(unrelated), "startup cleanup only removes updater-owned files");
            File.Delete(unrelated);
        } finally { cache.Delete(); }
        return count;
    }

    private sealed class AssetHandler : HttpMessageHandler
    {
        internal Func<string, HttpResponseMessage> Reply = _ => throw new Exception("Unexpected download");
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method != HttpMethod.Get || request.Headers.Authorization is not null) throw new Exception("Only anonymous GET is expected");
            Calls++;
            return Task.FromResult(Reply(request.RequestUri!.AbsoluteUri));
        }
    }
}
