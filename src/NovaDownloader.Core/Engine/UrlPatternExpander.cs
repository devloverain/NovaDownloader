using System.Text.RegularExpressions;

namespace NovaDownloader.Core.Engine;

/// <summary>
/// Expands IDM-style URL batch patterns such as:
///   https://example.com/file[001-100].zip
///   https://example.com/part[1-10:2].rar
///   https://example.com/img_[a-f].png
/// Also parses plain-text URL lists (.txt import).
/// </summary>
public static partial class UrlPatternExpander
{
    private const int MaxExpandedUrls = 2000;

    [GeneratedRegex(@"\[(\d+)-(\d+)(?::(\d+))?\]|\[([a-zA-Z])-([a-zA-Z])\]")]
    private static partial Regex BracketPatternRegex();

    public static List<string> Expand(string pattern, int maxCount = MaxExpandedUrls)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return [];
        var trimmed = pattern.Trim();

        var match = BracketPatternRegex().Match(trimmed);
        if (!match.Success)
        {
            return [trimmed];
        }

        var results = new List<string>();

        if (match.Groups[1].Success && match.Groups[2].Success)
        {
            var startStr = match.Groups[1].Value;
            var endStr = match.Groups[2].Value;
            int step = match.Groups[3].Success && int.TryParse(match.Groups[3].Value, out var s) && s > 0 ? s : 1;

            if (!int.TryParse(startStr, out int start) || !int.TryParse(endStr, out int end))
                return [trimmed];

            int padWidth = startStr.StartsWith('0') || endStr.StartsWith('0')
                ? Math.Max(startStr.Length, endStr.Length)
                : 0;

            bool ascending = end >= start;
            for (int n = start; ascending ? n <= end : n >= end; n += ascending ? step : -step)
            {
                if (results.Count >= maxCount) break;
                var token = padWidth > 0 ? n.ToString().PadLeft(padWidth, '0') : n.ToString();
                var candidate = string.Concat(trimmed.AsSpan(0, match.Index), token, trimmed.AsSpan(match.Index + match.Length));
                results.AddRange(Expand(candidate, maxCount - results.Count));
            }
        }
        else if (match.Groups[4].Success && match.Groups[5].Success)
        {
            char startChar = match.Groups[4].Value[0];
            char endChar = match.Groups[5].Value[0];
            bool ascending = endChar >= startChar;
            for (char c = startChar; ascending ? c <= endChar : c >= endChar; c = (char)(c + (ascending ? 1 : -1)))
            {
                if (results.Count >= maxCount) break;
                var candidate = string.Concat(trimmed.AsSpan(0, match.Index), c.ToString(), trimmed.AsSpan(match.Index + match.Length));
                results.AddRange(Expand(candidate, maxCount - results.Count));
            }
        }

        return results;
    }

    public static List<string> ParseUrlList(string rawText, int maxCount = MaxExpandedUrls)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var urls = new List<string>();

        var lines = rawText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            if (line.StartsWith('#') || line.StartsWith("//")) continue;
            foreach (var expanded in Expand(line, maxCount - urls.Count))
            {
                if (urls.Count >= maxCount) break;
                if (IsSupportedDownloadUrl(expanded) && seen.Add(expanded))
                {
                    urls.Add(expanded);
                }
            }
        }

        return urls;
    }

    public static bool IsSupportedDownloadUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (url.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) return true;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" or "ftp" or "ftps";
    }
}
