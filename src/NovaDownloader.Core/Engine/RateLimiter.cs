using System.Diagnostics;

namespace NovaDownloader.Core.Engine;

/// <summary>
/// Thread-safe, live-adjustable token-bucket rate limiter.
/// Supports hierarchical throttling (e.g. [taskLimiter, queueLimiter, globalLimiter]).
/// BytesPerSecond &lt;= 0 means unlimited.
/// </summary>
public sealed class RateLimiter
{
    private const int MaxAcquireChunkBytes = 16 * 1024;
    private readonly Lock _lock = new();
    private long _bytesPerSecond;
    private double _availableTokens;
    private long _lastTimestamp = Stopwatch.GetTimestamp();

    public RateLimiter(long bytesPerSecond = 0)
    {
        _bytesPerSecond = Math.Max(0, bytesPerSecond);
        _availableTokens = _bytesPerSecond;
    }

    public long BytesPerSecond
    {
        get => Interlocked.Read(ref _bytesPerSecond);
        set
        {
            var clamped = Math.Max(0, value);
            lock (_lock)
            {
                Interlocked.Exchange(ref _bytesPerSecond, clamped);
                _availableTokens = Math.Min(_availableTokens, Math.Max(clamped, MaxAcquireChunkBytes));
                _lastTimestamp = Stopwatch.GetTimestamp();
            }
        }
    }

    public async ValueTask AcquireAsync(int bytes, CancellationToken cancellationToken = default)
    {
        if (bytes <= 0) return;

        int remaining = bytes;
        while (remaining > 0)
        {
            var rate = Interlocked.Read(ref _bytesPerSecond);
            if (rate <= 0) return;

            int request = Math.Min(remaining, MaxAcquireChunkBytes);
            double waitMs = 0;

            lock (_lock)
            {
                rate = _bytesPerSecond;
                if (rate <= 0) return;

                var now = Stopwatch.GetTimestamp();
                var elapsedSec = Math.Max(0, (now - _lastTimestamp) / (double)Stopwatch.Frequency);
                _lastTimestamp = now;

                double burst = Math.Max(rate, MaxAcquireChunkBytes * 2);
                _availableTokens = Math.Min(burst, _availableTokens + elapsedSec * rate);

                if (_availableTokens >= request)
                {
                    _availableTokens -= request;
                    remaining -= request;
                    continue;
                }

                double deficit = request - _availableTokens;
                _availableTokens = 0;
                remaining -= request;
                waitMs = (deficit / rate) * 1000.0;
            }

            if (waitMs >= 1.0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(waitMs, 1000.0)), cancellationToken);
            }
        }
    }

    /// <summary>
    /// Acquires bandwidth tokens from every active limiter in the hierarchy (task -> queue -> global).
    /// </summary>
    public static async ValueTask AcquireHierarchyAsync(int bytes, IReadOnlyList<RateLimiter?> limiters, CancellationToken cancellationToken = default)
    {
        if (bytes <= 0 || limiters.Count == 0) return;

        int remaining = bytes;
        while (remaining > 0)
        {
            int chunk = Math.Min(remaining, MaxAcquireChunkBytes);
            for (int i = 0; i < limiters.Count; i++)
            {
                var limiter = limiters[i];
                if (limiter != null && limiter.BytesPerSecond > 0)
                {
                    await limiter.AcquireAsync(chunk, cancellationToken);
                }
            }
            remaining -= chunk;
        }
    }
}
