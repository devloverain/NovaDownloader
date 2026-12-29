using System.Collections.Concurrent;

namespace NovaDownloader.Core.Engine;

/// <summary>
/// Tracks adaptive per-host connection caps discovered when servers reject excess parallel requests
/// (e.g. HTTP 429, 503, or 403 after a successful probe, or connection resets before data arrives).
/// </summary>
public sealed class HostConnectionLimits
{
    private sealed record HostLimitEntry(int MaxConnections, DateTimeOffset ExpiresAt);

    private readonly ConcurrentDictionary<string, HostLimitEntry> _limits = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _ttl;

    public HostConnectionLimits(TimeSpan? ttl = null)
    {
        _ttl = ttl ?? TimeSpan.FromMinutes(30);
    }

    public int ClampConnections(string url, int requested)
    {
        if (requested <= 1) return 1;
        if (!TryGetHost(url, out var host)) return requested;

        if (_limits.TryGetValue(host, out var entry))
        {
            if (DateTimeOffset.UtcNow <= entry.ExpiresAt)
            {
                return Math.Clamp(Math.Min(requested, entry.MaxConnections), 1, requested);
            }
            _limits.TryRemove(host, out _);
        }

        return requested;
    }

    public void RecordLimit(string url, int allowedConnections)
    {
        if (!TryGetHost(url, out var host)) return;
        int clamped = Math.Max(1, allowedConnections);
        var expires = DateTimeOffset.UtcNow.Add(_ttl);

        _limits.AddOrUpdate(
            host,
            _ => new HostLimitEntry(clamped, expires),
            (_, existing) => new HostLimitEntry(
                DateTimeOffset.UtcNow <= existing.ExpiresAt
                    ? Math.Min(existing.MaxConnections, clamped)
                    : clamped,
                expires));
    }

    public void Clear(string url)
    {
        if (TryGetHost(url, out var host))
        {
            _limits.TryRemove(host, out _);
        }
    }

    private static bool TryGetHost(string url, out string host)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            host = uri.Host;
            return true;
        }
        host = string.Empty;
        return false;
    }
}
