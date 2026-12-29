using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace NovaDownloader.UI.Services;

public sealed record HuggingFaceFileItem(
    string RepoId,
    string FilePath,
    long SizeBytes,
    string? Sha256,
    string DownloadUrl,
    bool IsSelected = true)
{
    public string FormattedSize => Core.Utils.FormatUtils.FormatBytes(SizeBytes);
}

/// <summary>
/// Fetches downloadable model files (GGUF, safetensors, config, etc.) from Hugging Face
/// or compatible mirrors (e.g. hf-mirror.com) with optional access token and SHA-256 hashes.
/// </summary>
public sealed class HuggingFaceService
{
    public static string NormalizeRepoId(string input)
    {
        var trimmed = (input ?? string.Empty).Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 2)
                return $"{segments[0]}/{segments[1]}";
        }
        return trimmed.Trim('/');
    }

    public async Task<List<HuggingFaceFileItem>> ListModelFilesAsync(
        string repoInput,
        string? mirrorBaseUrl = null,
        string? accessToken = null,
        CancellationToken ct = default)
    {
        var repoId = NormalizeRepoId(repoInput);
        if (string.IsNullOrWhiteSpace(repoId) || !repoId.Contains('/'))
            throw new ArgumentException("Enter a model repo like 'Qwen/Qwen3-8B' or a Hugging Face URL.");

        var baseUrl = string.IsNullOrWhiteSpace(mirrorBaseUrl)
            ? "https://huggingface.co"
            : mirrorBaseUrl.Trim().TrimEnd('/');

        var apiUrl = $"{baseUrl}/api/models/{repoId}?blobs=true";

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NovaDownloader/1.3");
        if (!string.IsNullOrWhiteSpace(accessToken))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());
        }

        using var resp = await client.GetAsync(apiUrl, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);

        using var doc = JsonDocument.Parse(json);
        var items = new List<HuggingFaceFileItem>();

        if (!doc.RootElement.TryGetProperty("siblings", out var siblings) || siblings.ValueKind != JsonValueKind.Array)
            return items;

        foreach (var sib in siblings.EnumerateArray())
        {
            var rfilename = sib.TryGetProperty("rfilename", out var rf) ? rf.GetString() : null;
            if (string.IsNullOrWhiteSpace(rfilename)) continue;

            long size = 0;
            if (sib.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var szVal))
                size = szVal;

            string? sha256 = null;
            if (sib.TryGetProperty("lfs", out var lfs) && lfs.ValueKind == JsonValueKind.Object)
            {
                if (lfs.TryGetProperty("size", out var lfsSz) && lfsSz.TryGetInt64(out var lfsSzVal))
                    size = lfsSzVal;
                if (lfs.TryGetProperty("sha256", out var lfsSha))
                    sha256 = lfsSha.GetString();
            }

            var encodedPath = string.Join('/', rfilename.Split('/').Select(Uri.EscapeDataString));
            var downloadUrl = $"{baseUrl}/{repoId}/resolve/main/{encodedPath}?download=true";

            bool preselect = rfilename.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
                          || rfilename.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)
                          || rfilename.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

            items.Add(new HuggingFaceFileItem(repoId, rfilename, size, sha256, downloadUrl, preselect));
        }

        return items.OrderByDescending(i => i.FilePath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(i => i.FilePath.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase))
                    .ThenBy(i => i.FilePath)
                    .ToList();
    }
}
