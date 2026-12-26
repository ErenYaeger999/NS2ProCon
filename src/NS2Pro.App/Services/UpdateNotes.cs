using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace NS2Pro.App.Services;

internal sealed record UpdateNote(string Version, string Date, string Text);

internal static class UpdateNotes
{
    private const int MaxCharacters = 12000;
    private static readonly Regex Heading = new(
        @"^## +[vV]?([0-9.]+(?:-[\w.-]+)?) +— +([0-9]{4}-[0-9]{2}-[0-9]{2}) *$",
        RegexOptions.Multiline | RegexOptions.NonBacktracking);
    private static readonly Regex Link = new(@"!?\[([^\]]*)\]\([^)]*\)", RegexOptions.NonBacktracking);
    private static readonly Lazy<IReadOnlyList<UpdateNote>> Embedded = new(() => {
        using var file = typeof(UpdateNotes).Assembly.GetManifestResourceStream("NS2Pro.App.Changelog.md");
        if (file is null) return [];
        using var reader = new StreamReader(file);
        return ParseHistory(reader.ReadToEnd()).ToArray();
    });

    internal static IReadOnlyList<UpdateNote> History => Embedded.Value;

    internal static IEnumerable<UpdateNote> ParseHistory(string markdown)
    {
        markdown = markdown.TrimStart('\uFEFF').ReplaceLineEndings("\n");
        var headings = Heading.Matches(markdown);
        for (int i = 0; i < headings.Count; i++) {
            var heading = headings[i];
            int end = i + 1 < headings.Count ? headings[i + 1].Index : markdown.Length;
            string body = markdown[(heading.Index + heading.Length)..end];
            if (PlainText(body) is { } text)
                yield return new(heading.Groups[1].Value, heading.Groups[2].Value, text);
        }
    }

    // Only plain text reaches WinUI. Omit standalone download/link rows, retain inline labels.
    internal static string? PlainText(string markdown)
    {
        bool truncated = markdown.Length > MaxCharacters;
        if (truncated) markdown = markdown[..(char.IsHighSurrogate(markdown[MaxCharacters - 1]) ? MaxCharacters - 1 : MaxCharacters)];
        var result = new StringBuilder();
        using var reader = new StringReader(markdown.ReplaceLineEndings("\n"));
        while (reader.ReadLine() is { } raw) {
            string line = raw.Trim().Replace("**", "").Replace("`", "");
            if (line.Length == 0 || line is "---" or "***") continue;
            if (Link.IsMatch(line)) {
                if (Link.Replace(line, "").Trim(' ', '\t', '　', '·', '|').Length == 0) continue;
                line = Link.Replace(line, "$1");
            }
            line = line.TrimStart('#').TrimStart();
            if (line.StartsWith("- ") || line.StartsWith("* ")) line = "• " + line[2..];
            if (result.Length > 0) result.Append("\n\n");
            foreach (char c in line)
                if (!char.IsControl(c) && c is not (>= '\u202a' and <= '\u202e') && c is not (>= '\u2066' and <= '\u2069'))
                    result.Append(c);
        }
        if (truncated) result.Append("\n\n内容较长，请在 GitHub 查看完整说明。");
        return result.Length == 0 ? null : result.ToString().Trim();
    }
}

public sealed partial class UpdateService
{
    // The rate-limit fallback returns a verified tag but no body. Fetch notes only on demand,
    // from that exact tag. This path never supplies installer metadata.
    internal async Task<string?> ReadTaggedNotesAsync(UpdateCheckResult release, CancellationToken token)
    {
        if (release.State != UpdateCheckState.Available || release.Tag is not { Length: <= 64 } tag ||
            release.LatestVersion is not { } version || Compare(tag, new Version(0, 0)).LatestVersion != version) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try {
            var url = $"https://raw.githubusercontent.com/ErenYaeger999/NS2ProCon/{tag}/CHANGELOG.md";
            using var response = await (client ?? SharedClient).GetAsync(url, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            var note = UpdateNotes.ParseHistory(Encoding.UTF8.GetString(bytes)).FirstOrDefault();
            return note?.Version == version ? note.Text : null;
        } catch (Exception error) when (error is HttpRequestException or OperationCanceledException) {
            return null;
        }
    }
}
