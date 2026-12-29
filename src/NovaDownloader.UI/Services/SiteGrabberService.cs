using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace NovaDownloader.UI.Services;

public sealed record GrabbedLink(string Url, string FileName, string Extension, string SourcePage, bool IsSelected = true);

/// <summary>
/// Async BFS site crawler that discovers downloadable links with depth limits,
/// same-domain enforcement, and extension filtering.
/// </summary>
public sealed partial class SiteGrabberService
{
    [GeneratedRegex(@"(?:href|src)\s*=\s*[""']([^""'#]+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex LinkRegex();

    public async Task<List<GrabbedLink>> CrawlAsync(
        string startUrl,
        int maxDepth,
        bool sameDomainOnly,
        IReadOnlyCollection<string> allowedExtensions,
        string? cookies = null,
        string? userAgent = null,
        int maxPages = 60,
        Action<string>? onProgress = null,
        Action<GrabbedLink>? onLinkFound = null,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(startUrl, UriKind.Absolute, out var rootUri))
            throw new ArgumentException("Invalid starting URL.", nameof(startUrl));

        var extSet = new HashSet<string>(
            allowedExtensions.Select(e => e.StartsWith('.') ? e.ToLowerInvariant() : "." + e.ToLowerInvariant()),
            StringComparer.OrdinalIgnoreCase);

        var visitedPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var discoveredLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<GrabbedLink>();
        var queue = new Queue<(Uri Url, int Depth)>();
        queue.Enqueue((rootUri, 0));

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        if (!string.IsNullOrWhiteSpace(userAgent))
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
        else
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "NovaDownloader-Grabber/1.0");

        if (!string.IsNullOrWhiteSpace(cookies))
            client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookies);

        while (queue.Count > 0 && visitedPages.Count < maxPages && !cancellationToken.IsCancellationRequested)
        {
            var (currentUrl, depth) = queue.Dequeue();
            if (!visitedPages.Add(currentUrl.ToString())) continue;

            onProgress?.Invoke($"Scanning ({visitedPages.Count}/{maxPages}): {currentUrl}");

            string html;
            try
            {
                using var resp = await client.GetAsync(currentUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (!resp.IsSuccessStatusCode) continue;

                var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (!mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)) continue;

                html = await resp.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                continue;
            }

            foreach (Match m in LinkRegex().Matches(html))
            {
                var raw = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
                if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                    || raw.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!Uri.TryCreate(currentUrl, raw, out var resolved)) continue;
                if (resolved.Scheme is not ("http" or "https")) continue;

                var ext = Path.GetExtension(resolved.AbsolutePath).ToLowerInvariant();
                if (!string.IsNullOrEmpty(ext) && (extSet.Count == 0 || extSet.Contains(ext)))
                {
                    if (discoveredLinks.Add(resolved.ToString()))
                    {
                        var fileName = Uri.UnescapeDataString(Path.GetFileName(resolved.AbsolutePath));
                        var item = new GrabbedLink(resolved.ToString(), fileName, ext, currentUrl.ToString(), IsSelected: true);
                        results.Add(item);
                        onLinkFound?.Invoke(item);
                    }
                    continue;
                }

                if (depth < maxDepth
                    && (!sameDomainOnly || string.Equals(resolved.Host, rootUri.Host, StringComparison.OrdinalIgnoreCase))
                    && ext is "" or ".html" or ".htm" or ".php" or ".aspx" or ".jsp"
                    && !visitedPages.Contains(resolved.ToString()))
                {
                    queue.Enqueue((resolved, depth + 1));
                }
            }
        }

        onProgress?.Invoke($"Done — found {results.Count} file(s) across {visitedPages.Count} page(s).");
        return results;
    }
}
