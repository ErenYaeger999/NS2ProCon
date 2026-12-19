using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NS2Pro.App.Services;

internal readonly record struct UpdateProgress(long Received, long? Total, bool Verifying = false);

public sealed partial class UpdateService
{
    private const int MaxSetup = 200 * 1024 * 1024;
    private const int MaxChecksums = 16 * 1024;
    private const string AssetRoot = "https://github.com/ErenYaeger999/NS2ProCon/releases/download/";
    private static string SetupName(string version) => $"NS2Pro-{version}-win-x64-setup.exe";
    private static string AssetUrl(string tag, string name) => AssetRoot + tag + "/" + name;
    private static bool ValidHash(string hash) => hash.Length == 64 && hash.All(Uri.IsHexDigit);

    private static UpdateCheckResult WithAsset(UpdateCheckResult result, JsonElement assets)
    {
        var invalid = result with { InvalidAsset = true };
        if (assets.ValueKind != JsonValueKind.Array) return invalid;
        var expected = SetupName(result.LatestVersion!);
        UpdateCheckResult? found = null;
        foreach (var item in assets.EnumerateArray()) {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("name", out var name) ||
                name.ValueKind != JsonValueKind.String || name.GetString() != expected) continue;
            if (found is not null || !item.TryGetProperty("state", out var state) || !state.ValueEquals("uploaded") ||
                !item.TryGetProperty("browser_download_url", out var link) || !link.ValueEquals(AssetUrl(result.Tag!, expected)) ||
                !item.TryGetProperty("size", out var size) || !size.TryGetInt64(out long bytes) || bytes is <= 0 or > MaxSetup)
                return invalid;
            string? digest = null;
            if (item.TryGetProperty("digest", out var hash) && hash.ValueKind != JsonValueKind.Null) {
                if (hash.ValueKind != JsonValueKind.String || hash.GetString() is not { } value ||
                    !value.StartsWith("sha256:", StringComparison.Ordinal) || !ValidHash(value[7..])) return invalid;
                digest = value[7..];
            }
            found = result with { Digest = digest, Bytes = bytes };
        }
        return found ?? invalid;
    }

    // Never execute a URL supplied by metadata. Only a numeric tag and the fixed filename
    // enter the request. The signed delivery URL is short-lived and must stay out of logs.
    private async Task<HttpResponseMessage> OpenAssetAsync(string tag, string file, Version current, CancellationToken token)
    {
        var origin = new Uri(AssetUrl(tag, file));
        var url = origin;
        static bool DeliveryHost(Uri address) =>
            address.IsAbsoluteUri && address.Scheme == "https" && address.IsDefaultPort &&
            address.UserInfo.Length == 0 && address.Fragment.Length == 0 &&
            address.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";
        for (int hop = 0; hop <= 3; hop++) {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("NS2ProCon/" + Normalize(current).ToString(3));
            var response = await (client ?? SharedClient).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            try {
                var actual = response.RequestMessage?.RequestUri ?? url;
                if (actual != origin && !DeliveryHost(actual)) throw new InvalidDataException("下载来源异常，已停止更新。");
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
                        HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect) {
                    var next = response.Headers.Location;
                    if (next is null || !DeliveryHost(next)) throw new InvalidDataException("下载跳转异常，已停止更新。");
                    url = next;
                    response.Dispose();
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("Release 附件不可用", null, response.StatusCode);
                return response;
            } catch { response.Dispose(); throw; }
        }
        throw new InvalidDataException("下载跳转次数过多。");
    }

    private async Task CopyAssetAsync(string tag, string name, Version current, Stream output, int limit,
        long? expected, IProgress<UpdateProgress>? progress, CancellationToken token)
    {
        using var response = await OpenAssetAsync(tag, name, current, token).ConfigureAwait(false);
        var length = response.Content.Headers.ContentLength;
        if (length is <= 0 || length > limit || (expected.HasValue && length.HasValue && length != expected))
            throw new InvalidDataException("更新文件大小异常。");
        long? total = expected ?? length;
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try {
            long received = 0, next = 0;
            while (true) {
                idle.CancelAfter(TimeSpan.FromSeconds(45));
                int count = await source.ReadAsync(buffer.AsMemory(), idle.Token).ConfigureAwait(false);
                if (count == 0) break;
                received += count;
                if (received > limit || received > total) throw new InvalidDataException("更新文件超出预期大小。");
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                if (Stopwatch.GetTimestamp() >= next) {
                    progress?.Report(new(received, total));
                    next = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 8;
                }
            }
            if (received == 0 || (total.HasValue && received != total)) throw new InvalidDataException("更新文件下载不完整。");
            progress?.Report(new(received, total, true));
        } finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static string ParseChecksum(string text, string file)
    {
        string? result = null;
        foreach (var line in text.TrimStart('\uFEFF').Split('\n')) {
            var match = Regex.Match(line.TrimEnd('\r'), @"\A([a-fA-F0-9]{64})[ \t]+\*?([^/\\]+)\z");
            if (!match.Success || match.Groups[2].Value != file) continue;
            if (result is not null) throw new InvalidDataException("安装包校验记录重复。");
            result = match.Groups[1].Value;
        }
        return result ?? throw new InvalidDataException("未找到对应安装包的 SHA-256 校验值。");
    }

    internal async Task<VerifiedInstaller> DownloadAsync(UpdateCheckResult release, Version current, string cache,
        IProgress<UpdateProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (release.State != UpdateCheckState.Available || release.InvalidAsset ||
            release.LatestVersion is not { } version || release.Tag is not { } tag ||
            Compare(tag, current) is not { State: UpdateCheckState.Available } parsed || parsed.LatestVersion != version)
            throw new InvalidDataException("该版本缺少可用的 Windows 安装包，请重新检查更新。");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        string file = SetupName(version);
        string? digest = release.Digest;
        if (digest is null) {
            // The public Release redirect still works when unauthenticated REST is rate limited.
            using var checksums = new MemoryStream();
            await CopyAssetAsync(tag, "SHA256SUMS.txt", current, checksums, MaxChecksums, null, null, timeout.Token).ConfigureAwait(false);
            digest = ParseChecksum(Encoding.UTF8.GetString(checksums.ToArray()), file);
        }
        Directory.CreateDirectory(cache);
        string path = Path.Combine(cache, $"NS2Pro-{Guid.NewGuid():N}.exe");
        var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        FileStream? locked = null;
        try {
            await using (output.ConfigureAwait(false)) {
                await CopyAssetAsync(tag, file, current, output, MaxSetup, release.Bytes, progress, timeout.Token).ConfigureAwait(false);
            }
            // Verify the on-disk bytes with write and delete sharing denied until setup accepts the handoff.
            locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            var sha = await SHA256.HashDataAsync(locked, timeout.Token).ConfigureAwait(false);
            if (!Convert.ToHexString(sha).Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装包 SHA-256 校验失败，已取消安装。");
            return new VerifiedInstaller(locked, Version.Parse(version));
        } catch { locked?.Dispose(); VerifiedInstaller.Remove(path); throw; }
    }
}

internal sealed class VerifiedInstaller(FileStream locked, Version version) : IDisposable
{
    internal string Path => locked.Name;
    internal void CheckVersion()
    {
        var info = FileVersionInfo.GetVersionInfo(Path);
        var actual = new Version(info.ProductMajorPart, info.ProductMinorPart, info.ProductBuildPart, info.ProductPrivatePart);
        if (actual != new Version(version.Major, version.Minor, version.Build, Math.Max(0, version.Revision)) ||
            !string.Equals(info.ProductName?.Trim(), "NS2Pro手柄PC连接器", StringComparison.Ordinal))
            throw new InvalidDataException("安装程序的产品或版本号与发布信息不符。");
    }

    internal static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Inno may hold its executable until after the new app starts. Only remove our own old downloads.
    internal static void CleanCache(string cache)
    {
        try {
            if (!Directory.Exists(cache)) return;
            foreach (var file in Directory.EnumerateFiles(cache, "NS2Pro-*.exe"))
                if (Regex.IsMatch(System.IO.Path.GetFileName(file), @"\ANS2Pro-[a-f0-9]{32}\.exe\z")) Remove(file);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose() { locked.Dispose(); Remove(Path); }
}
