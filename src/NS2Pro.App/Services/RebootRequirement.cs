using System.Text.Json;
using System.Text.Json.Serialization;

namespace NS2Pro.App.Services;

internal static partial class RebootRequirement
{
    private readonly record struct RestartMarker(long Boot);

    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(RestartMarker))]
    private sealed partial class RestartJsonContext : JsonSerializerContext { }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> Warnings = new(StringComparer.OrdinalIgnoreCase);
    private static long Boot => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Environment.TickCount64;

    public static string? LastWarning(string file)
    {
        lock (Gate) return Warnings.GetValueOrDefault(file);
    }

    public static void Mark(string file)
    {
        lock (Gate) {
            AtomicFile.Write(file, JsonSerializer.Serialize(new RestartMarker(Boot), RestartJsonContext.Default.RestartMarker));
            Warnings.Remove(file);
        }
    }

    public static bool IsPending(string file)
    {
        lock (Gate) {
            if (!File.Exists(file)) return false;
            try {
                try {
                    using var json = JsonDocument.Parse(File.ReadAllText(file));
                    if (json.RootElement.ValueKind == JsonValueKind.Object &&
                        json.RootElement.TryGetProperty("Boot", out var value) && value.ValueKind == JsonValueKind.Number &&
                        value.TryGetInt64(out long previous) && previous > 0) {
                        Warnings.Remove(file);
                        long current = Boot;
                        if (previous > current - 30_000 && previous < current + 30_000) return true;
                        File.Delete(file);
                        return false;
                    }
                } catch (Exception error) when (error is JsonException or InvalidOperationException) { }
                // Preserve malformed evidence, then let the actual driver probe decide.
                File.Move(file, file + "." + Guid.NewGuid().ToString("N") + ".invalid");
                Warnings[file] = "重启记录损坏，已保留副本。请以驱动检测结果为准，可重新检测。";
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                Warnings[file] = "无法处理重启记录，已保留原文件。请检查文件权限后重新检测驱动。";
            }
            return false;
        }
    }
}
