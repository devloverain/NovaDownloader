using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using NovaDownloader.Core.Configuration;
using NovaDownloader.Core.Models;
using NovaDownloader.Core.Utils;

namespace NovaDownloader.Core.Engine;

/// <summary>
/// High-performance multi-segment HTTP(S) download engine featuring:
/// - Single-round-trip GET Range: bytes=0- probe (reuses worker #0 stream)
/// - Dynamic work-stealing segmentation (eliminates slow tail connections)
/// - Adaptive per-host connection limits &amp; exponential backoff retries with jitter
/// - Crash-safe If-Range (ETag / Last-Modified) resume validation + FlushToDisk checkpoints
/// - NTFS sparse file allocation &amp; free-space check
/// - Hierarchical token-bucket speed limiter (task -> queue -> global)
/// - Request header forwarding (Cookie, Referer, User-Agent, custom headers, POST)
/// - Mirror round-robin &amp; RefreshUrlAsync support
/// </summary>
public class MultiSegmentDownloader : IDownloadEngine
{
    private const long AlignmentBytes = 4096;

    private HttpClient _httpClient;
    private readonly DownloaderOptions _options;
    private readonly bool _ownsHttpClient;
    private readonly RateLimiter _globalLimiter;
    private readonly HostConnectionLimits _hostLimits = new();
    private readonly ConcurrentDictionary<Guid, RateLimiter> _taskLimiters = new();
    private readonly ConcurrentDictionary<string, RateLimiter> _queueLimiters = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler<DownloadProgressEventArgs>? ProgressUpdated;
    public event EventHandler<DownloadTask>? TaskCompleted;
    public event EventHandler<(DownloadTask Task, Exception Error)>? TaskFailed;

    public RateLimiter GlobalLimiter => _globalLimiter;
    public HostConnectionLimits HostLimits => _hostLimits;

    public MultiSegmentDownloader(DownloaderOptions? options = null, HttpClient? httpClient = null)
    {
        _options = options ?? new DownloaderOptions();
        _globalLimiter = new RateLimiter(_options.MaxDownloadSpeedBytesPerSec);

        if (httpClient != null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = BuildHttpClient();
            _ownsHttpClient = true;
        }
    }

    private HttpClient BuildHttpClient()
    {
        var proxy = SocketsHttpHandlerFactory.CreateProxy(
            _options.ProxyEnabled,
            _options.ProxyAddress,
            _options.ProxyUsername,
            _options.ProxyPassword);
        return SocketsHttpHandlerFactory.CreateClient(
            maxConnectionsPerServer: _options.MaxConnectionsPerServer,
            userAgent: _options.UserAgent,
            timeout: TimeSpan.FromSeconds(Math.Max(30, _options.ConnectionTimeoutSeconds * 2)),
            proxy: proxy);
    }

    public void RefreshHttpClient()
    {
        _globalLimiter.BytesPerSecond = _options.MaxDownloadSpeedBytesPerSec;
        if (!_ownsHttpClient) return;

        var old = _httpClient;
        _httpClient = BuildHttpClient();
        old.Dispose();
    }

    public void SetQueueSpeedLimit(string queueId, long bytesPerSecond)
    {
        if (string.IsNullOrWhiteSpace(queueId)) return;
        var limiter = _queueLimiters.GetOrAdd(queueId, _ => new RateLimiter(bytesPerSecond));
        limiter.BytesPerSecond = bytesPerSecond;
    }

    public void SetTaskSpeedLimit(Guid taskId, long bytesPerSecond)
    {
        var limiter = _taskLimiters.GetOrAdd(taskId, _ => new RateLimiter(bytesPerSecond));
        limiter.BytesPerSecond = bytesPerSecond;
    }

    private IReadOnlyList<RateLimiter?> GetLimiterHierarchy(DownloadTask task)
    {
        _globalLimiter.BytesPerSecond = _options.MaxDownloadSpeedBytesPerSec;
        var taskLimiter = _taskLimiters.GetOrAdd(task.Id, _ => new RateLimiter(task.SpeedLimitBytesPerSec));
        taskLimiter.BytesPerSecond = task.SpeedLimitBytesPerSec;
        _queueLimiters.TryGetValue(task.QueueId, out var queueLimiter);
        return [taskLimiter, queueLimiter, _globalLimiter];
    }

    public async Task<ServerProbeResult> ProbeAsync(string url, CancellationToken cancellationToken = default)
        => await ProbeAsync(url, null, cancellationToken);

    public async Task<ServerProbeResult> ProbeAsync(string url, DownloadTask? requestContext, CancellationToken cancellationToken = default)
    {
        try
        {
            // Single-round-trip probe: GET with Range: bytes=0-
            using var getRequest = CreateRequest(HttpMethod.Get, url, requestContext);
            getRequest.Headers.Range = new RangeHeaderValue(0, null);

            using var getResponse = await _httpClient.SendAsync(getRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var finalUrl = getResponse.RequestMessage?.RequestUri?.ToString() ?? url;
            var etag = getResponse.Headers.ETag?.Tag;
            var lastModified = getResponse.Content.Headers.LastModified?.ToString("R");
            var contentType = getResponse.Content.Headers.ContentType?.MediaType;
            var fileName = ExtractFileName(getResponse, finalUrl);

            if (getResponse.StatusCode == HttpStatusCode.PartialContent)
            {
                var totalLength = getResponse.Content.Headers.ContentRange?.Length
                                  ?? getResponse.Content.Headers.ContentLength;
                return new ServerProbeResult(
                    Success: true,
                    ContentLength: totalLength,
                    SupportsRange: true,
                    SuggestedFileName: fileName,
                    ContentType: contentType,
                    ETag: etag,
                    LastModified: lastModified,
                    FinalUrl: finalUrl);
            }

            if (getResponse.IsSuccessStatusCode)
            {
                var totalLength = getResponse.Content.Headers.ContentLength;
                var acceptRanges = getResponse.Headers.AcceptRanges.Any(r =>
                    string.Equals(r, "bytes", StringComparison.OrdinalIgnoreCase));
                return new ServerProbeResult(
                    Success: true,
                    ContentLength: totalLength,
                    SupportsRange: acceptRanges,
                    SuggestedFileName: fileName,
                    ContentType: contentType,
                    ETag: etag,
                    LastModified: lastModified,
                    FinalUrl: finalUrl);
            }

            // Fallback to HEAD if GET Range was rejected with e.g. 416 or 405
            using var headRequest = CreateRequest(HttpMethod.Head, url, requestContext);
            using var headResponse = await _httpClient.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (headResponse.IsSuccessStatusCode)
            {
                return new ServerProbeResult(
                    Success: true,
                    ContentLength: headResponse.Content.Headers.ContentLength,
                    SupportsRange: headResponse.Headers.AcceptRanges.Any(r => string.Equals(r, "bytes", StringComparison.OrdinalIgnoreCase)),
                    SuggestedFileName: ExtractFileName(headResponse, headResponse.RequestMessage?.RequestUri?.ToString() ?? url),
                    ContentType: headResponse.Content.Headers.ContentType?.MediaType,
                    ETag: headResponse.Headers.ETag?.Tag,
                    LastModified: headResponse.Content.Headers.LastModified?.ToString("R"),
                    FinalUrl: headResponse.RequestMessage?.RequestUri?.ToString() ?? url);
            }

            return new ServerProbeResult(
                Success: false,
                ContentLength: null,
                SupportsRange: false,
                SuggestedFileName: ExtractFileName(null, url),
                ContentType: null,
                ErrorMessage: $"Server returned HTTP {(int)getResponse.StatusCode} {getResponse.ReasonPhrase}");
        }
        catch (Exception ex)
        {
            return new ServerProbeResult(
                Success: false,
                ContentLength: null,
                SupportsRange: false,
                SuggestedFileName: ExtractFileName(null, url),
                ContentType: null,
                ErrorMessage: ex.Message);
        }
    }

    public async Task<bool> RefreshUrlAsync(DownloadTask task, string newUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newUrl)) return false;

        var probe = await ProbeAsync(newUrl, task, cancellationToken);
        if (!probe.Success)
            return false;

        if (task.TotalBytes > 0 && probe.ContentLength.HasValue && probe.ContentLength.Value != task.TotalBytes)
        {
            throw new ValidatorMismatchException(
                $"New URL file size ({probe.ContentLength.Value:N0} B) does not match existing download ({task.TotalBytes:N0} B).");
        }

        task.Url = newUrl.Trim();
        task.FinalUrl = probe.FinalUrl ?? newUrl.Trim();
        if (!string.IsNullOrWhiteSpace(probe.ETag)) task.ETag = probe.ETag;
        if (!string.IsNullOrWhiteSpace(probe.LastModified)) task.LastModified = probe.LastModified;
        task.SupportsRange = probe.SupportsRange;
        task.ErrorMessage = null;
        return true;
    }

    public async Task InitializeTaskAsync(DownloadTask task, CancellationToken cancellationToken = default)
    {
        if (task.TotalBytes <= 0 || string.IsNullOrWhiteSpace(task.FinalUrl))
        {
            var probe = await ProbeAsync(task.Url, task, cancellationToken);
            if (probe.Success)
            {
                if (probe.ContentLength.HasValue && probe.ContentLength.Value > 0 && task.TotalBytes <= 0)
                {
                    task.TotalBytes = probe.ContentLength.Value;
                }
                if (task.Segments.Count == 0)
                {
                    task.SupportsRange = probe.SupportsRange;
                }
                task.FinalUrl ??= probe.FinalUrl ?? task.Url;
                task.ETag ??= probe.ETag;
                task.LastModified ??= probe.LastModified;

                if (string.IsNullOrWhiteSpace(task.FileName) && !string.IsNullOrWhiteSpace(probe.SuggestedFileName))
                {
                    task.FileName = probe.SuggestedFileName;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(task.FileName))
        {
            task.FileName = ExtractFileName(null, task.FinalUrl ?? task.Url);
        }

        task.FileName = FileUtils.SanitizeFileName(task.FileName);

        if (string.IsNullOrWhiteSpace(task.DestinationPath))
        {
            task.DestinationPath = Path.Combine(Environment.CurrentDirectory, task.FileName);
        }
        else if (Directory.Exists(task.DestinationPath) || Path.EndsInDirectorySeparator(task.DestinationPath))
        {
            task.DestinationPath = Path.Combine(task.DestinationPath, task.FileName);
        }

        if (task.Segments.Count == 0)
        {
            if (task.SupportsRange && task.TotalBytes > 0)
            {
                int segmentCount = CalculateOptimalSegments(task.TotalBytes, task.FinalUrl ?? task.Url);
                task.Segments = CreateSegments(task.TotalBytes, segmentCount, task.IncompleteFilePath);
            }
            else
            {
                task.Segments =
                [
                    new DownloadSegment
                    {
                        Index = 0,
                        StartOffset = 0,
                        EndOffset = task.TotalBytes > 0 ? task.TotalBytes - 1 : -1,
                        CurrentOffset = 0,
                        Status = SegmentStatus.Pending,
                        TempFilePath = task.IncompleteFilePath
                    }
                ];
            }
        }

        task.RecalculateDownloadedBytes();
    }

    public async Task DownloadAsync(DownloadTask task, CancellationToken cancellationToken = default)
    {
        if (task.Status == DownloadStatus.Completed && File.Exists(task.DestinationPath))
        {
            return;
        }

        await InitializeTaskAsync(task, cancellationToken);

        var destinationDir = Path.GetDirectoryName(Path.GetFullPath(task.DestinationPath));
        if (!string.IsNullOrEmpty(destinationDir) && !Directory.Exists(destinationDir))
        {
            Directory.CreateDirectory(destinationDir);
        }

        if (task.TotalBytes > 0)
        {
            SparseFileHelper.EnsureSufficientFreeSpace(task.IncompleteFilePath, task.TotalBytes);
        }

        var speedCalculator = new SpeedCalculator(_options.SpeedRollingWindowSeconds);
        task.Status = DownloadStatus.Downloading;
        task.ErrorMessage = null;

        using var progressCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var progressTask = RunProgressReportingLoopAsync(task, speedCalculator, progressCts.Token);

        try
        {
            if (task.SupportsRange && task.TotalBytes > 0)
            {
                await DownloadSegmentedDynamicAsync(task, speedCalculator, cancellationToken);
            }
            else
            {
                await DownloadSingleStreamAsync(task, speedCalculator, cancellationToken);
            }

            await progressCts.CancelAsync();
            try { await progressTask; } catch (OperationCanceledException) { }

            // Atomic move to final destination
            if (File.Exists(task.IncompleteFilePath))
            {
                File.Move(task.IncompleteFilePath, task.DestinationPath, overwrite: true);
            }

            if (File.Exists(task.DestinationPath))
            {
                var actualSize = new FileInfo(task.DestinationPath).Length;
                task.TotalBytes = task.TotalBytes > 0 ? task.TotalBytes : actualSize;
                task.DownloadedBytes = actualSize;
            }
            else if (task.TotalBytes > 0)
            {
                task.DownloadedBytes = task.TotalBytes;
            }

            task.SpeedBytesPerSec = 0;
            task.ActiveConnections = 0;
            task.EstimatedTimeRemaining = TimeSpan.Zero;
            task.Status = DownloadStatus.Completed;
            task.CompletedAt = DateTimeOffset.UtcNow;

            ProgressUpdated?.Invoke(this, new DownloadProgressEventArgs
            {
                TaskId = task.Id,
                DownloadedBytes = task.DownloadedBytes,
                TotalBytes = task.TotalBytes,
                ProgressPercentage = task.ProgressPercentage,
                SpeedBytesPerSec = 0,
                EstimatedTimeRemaining = TimeSpan.Zero,
                ActiveSegmentsCount = 0
            });

            TaskCompleted?.Invoke(this, task);
        }
        catch (OperationCanceledException)
        {
            await progressCts.CancelAsync();
            try { await progressTask; } catch (OperationCanceledException) { }

            task.SpeedBytesPerSec = 0;
            task.ActiveConnections = 0;
            task.EstimatedTimeRemaining = null;
            task.Status = DownloadStatus.Paused;
            foreach (var segment in task.Segments.Where(s => s.Status == SegmentStatus.Downloading))
            {
                segment.Status = SegmentStatus.Paused;
            }
            task.RecalculateDownloadedBytes();
        }
        catch (Exception ex)
        {
            await progressCts.CancelAsync();
            try { await progressTask; } catch (OperationCanceledException) { }

            task.SpeedBytesPerSec = 0;
            task.ActiveConnections = 0;
            task.EstimatedTimeRemaining = null;
            task.Status = DownloadStatus.Failed;
            task.ErrorMessage = ex.Message;
            foreach (var segment in task.Segments.Where(s => s.Status == SegmentStatus.Downloading))
            {
                segment.Status = SegmentStatus.Failed;
            }

            TaskFailed?.Invoke(this, (task, ex));
            throw;
        }
        finally
        {
            _taskLimiters.TryRemove(task.Id, out _);
        }
    }

    private async Task DownloadSegmentedDynamicAsync(
        DownloadTask task,
        SpeedCalculator speedCalculator,
        CancellationToken cancellationToken)
    {
        using var fileHandle = File.OpenHandle(
            task.IncompleteFilePath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.ReadWrite,
            FileOptions.Asynchronous);

        if (task.TotalBytes > 0)
        {
            if (_options.EnableSparseFiles)
            {
                SparseFileHelper.TryMarkSparse(fileHandle);
            }

            var length = RandomAccess.GetLength(fileHandle);
            if (length < task.TotalBytes)
            {
                RandomAccess.SetLength(fileHandle, task.TotalBytes);
            }
        }

        // Build candidate mirror URL list (FinalUrl/Url + Mirrors)
        var candidateUrls = BuildMirrorList(task);
        var benchedUrls = new ConcurrentDictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);

        // Lock guards dynamic segment table reads/splits
        var segLock = new Lock();
        var activeWorkers = 0;
        var nextSegmentIndex = task.Segments.Count > 0 ? task.Segments.Max(s => s.Index) + 1 : 0;

        int maxWorkers = CalculateOptimalSegments(task.TotalBytes, candidateUrls[0]);
        int targetWorkers = maxWorkers;
        int rrCursor = -1;
        bool isResuming = task.DownloadedBytes > 0;

        var limiters = GetLimiterHierarchy(task);

        // Validate If-Range once on resume if we have an ETag or Last-Modified
        bool validatorChecked = !isResuming || (string.IsNullOrWhiteSpace(task.ETag) && string.IsNullOrWhiteSpace(task.LastModified));

        DownloadSegment? AcquireNextOrSteal()
        {
            lock (segLock)
            {
                // 1. Prefer any unstarted/paused/failed incomplete segment
                var idle = task.Segments.FirstOrDefault(s =>
                    !s.IsComplete && s.Status != SegmentStatus.Downloading);
                if (idle != null)
                {
                    idle.Status = SegmentStatus.Downloading;
                    return idle;
                }

                // 2. Dynamic work stealing: split largest remaining active segment at midpoint (4 KiB aligned)
                if (!_options.EnableDynamicSegmentation)
                    return null;

                long minSplit = Math.Max(AlignmentBytes * 2, _options.MinSplitSizeBytes);
                DownloadSegment? victim = null;
                long largestRemaining = 0;

                foreach (var seg in task.Segments)
                {
                    if (seg.IsComplete || seg.Status != SegmentStatus.Downloading) continue;
                    long rem = seg.RemainingBytes;
                    if (rem > largestRemaining)
                    {
                        largestRemaining = rem;
                        victim = seg;
                    }
                }

                if (victim == null || largestRemaining < minSplit * 2)
                    return null;

                long splitPoint = victim.CurrentOffset + (largestRemaining / 2);
                splitPoint = (splitPoint / AlignmentBytes) * AlignmentBytes;
                if (splitPoint <= victim.CurrentOffset + AlignmentBytes || splitPoint >= victim.EndOffset - AlignmentBytes)
                    return null;

                long oldEnd = victim.EndOffset;
                victim.EndOffset = splitPoint - 1;

                var stolen = new DownloadSegment
                {
                    Index = nextSegmentIndex++,
                    StartOffset = splitPoint,
                    EndOffset = oldEnd,
                    CurrentOffset = splitPoint,
                    Status = SegmentStatus.Downloading,
                    TempFilePath = task.IncompleteFilePath
                };
                task.Segments.Add(stolen);
                return stolen;
            }
        }

        string PickUrl()
        {
            if (candidateUrls.Count == 1) return candidateUrls[0];
            var now = DateTimeOffset.UtcNow;
            for (int i = 0; i < candidateUrls.Count; i++)
            {
                int idx = Math.Abs(Interlocked.Increment(ref rrCursor)) % candidateUrls.Count;
                var url = candidateUrls[idx];
                if (!benchedUrls.TryGetValue(url, out var until) || now > until)
                    return url;
            }
            return candidateUrls[0];
        }

        var initialCount = Math.Max(1, Math.Min(maxWorkers, task.Segments.Count == 0 ? 1 : maxWorkers));
        var workerTasks = new List<Task>(initialCount);

        for (int workerId = 0; workerId < initialCount; workerId++)
        {
            int id = workerId;
            workerTasks.Add(Task.Run(async () =>
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    if (id >= Volatile.Read(ref targetWorkers))
                        break;

                    var segment = AcquireNextOrSteal();
                    if (segment == null)
                        break;

                    Interlocked.Increment(ref activeWorkers);
                    task.ActiveConnections = Volatile.Read(ref activeWorkers);

                    try
                    {
                        int consecutiveFailures = 0;
                        while (!segment.IsComplete && !cancellationToken.IsCancellationRequested)
                        {
                            long bytesAtAttemptStart = segment.CurrentOffset;
                            string url = PickUrl();
                            bool checkIfRange = false;

                            lock (segLock)
                            {
                                if (!validatorChecked)
                                {
                                    validatorChecked = true;
                                    checkIfRange = true;
                                }
                            }

                            try
                            {
                                using var request = CreateRequest(HttpMethod.Get, url, task);
                                request.Headers.Range = new RangeHeaderValue(segment.CurrentOffset, segment.EndOffset);

                                if (checkIfRange)
                                {
                                    if (!string.IsNullOrWhiteSpace(task.ETag) && !task.ETag.StartsWith("W/", StringComparison.Ordinal))
                                    {
                                        request.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue(task.ETag));
                                    }
                                    else if (!string.IsNullOrWhiteSpace(task.LastModified) && DateTimeOffset.TryParse(task.LastModified, out var lm))
                                    {
                                        request.Headers.IfRange = new RangeConditionHeaderValue(lm);
                                    }
                                }

                                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                                if (checkIfRange && response.StatusCode == HttpStatusCode.OK && isResuming)
                                {
                                    throw new ValidatorMismatchException(
                                        "Server returned 200 OK instead of 206 Partial Content (file may have changed on server). Restart the download.");
                                }

                                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Unauthorized)
                                {
                                    throw new HttpRequestException($"Fatal HTTP {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
                                }

                                // Server rejected parallel connection -> adapt per-host limit downward
                                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.Forbidden)
                                {
                                    int currentActive = Math.Max(1, Volatile.Read(ref activeWorkers) - 1);
                                    if (id > 0 && currentActive >= 1)
                                    {
                                        _hostLimits.RecordLimit(url, currentActive);
                                        Interlocked.Exchange(ref targetWorkers, Math.Min(Volatile.Read(ref targetWorkers), currentActive));
                                    }
                                    if (candidateUrls.Count > 1)
                                    {
                                        benchedUrls[url] = DateTimeOffset.UtcNow.AddSeconds(30);
                                    }
                                    throw new HttpRequestException($"Server throttled connection (HTTP {(int)response.StatusCode})", null, response.StatusCode);
                                }

                                response.EnsureSuccessStatusCode();

                                if (response.StatusCode == HttpStatusCode.PartialContent && task.TotalBytes > 0)
                                {
                                    var crLen = response.Content.Headers.ContentRange?.Length;
                                    if (crLen.HasValue && crLen.Value != task.TotalBytes)
                                    {
                                        throw new ValidatorMismatchException(
                                            $"Remote file size changed ({crLen.Value:N0} B vs expected {task.TotalBytes:N0} B). Restart required.");
                                    }
                                }

                                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                                byte[] rentedBuffer = ArrayPool<byte>.Shared.Rent(Math.Max(64 * 1024, _options.BufferSize));
                                try
                                {
                                    while (true)
                                    {
                                        cancellationToken.ThrowIfCancellationRequested();

                                        long currentEnd = segment.EndOffset; // re-read atomic end in case stolen
                                        long cur = segment.CurrentOffset;
                                        if (cur > currentEnd) break;

                                        int bytesToRead = (int)Math.Min(rentedBuffer.Length, currentEnd - cur + 1);
                                        int bytesRead = await stream.ReadAsync(rentedBuffer.AsMemory(0, bytesToRead), cancellationToken);
                                        if (bytesRead == 0)
                                        {
                                            break;
                                        }

                                        // Re-check boundary in case another worker shrunk EndOffset during ReadAsync
                                        long allowedEnd = segment.EndOffset;
                                        int bytesToWrite = (int)Math.Min(bytesRead, Math.Max(0, allowedEnd - cur + 1));
                                        if (bytesToWrite <= 0) break;

                                        await RandomAccess.WriteAsync(fileHandle, rentedBuffer.AsMemory(0, bytesToWrite), cur, cancellationToken);
                                        segment.CurrentOffset = cur + bytesToWrite;
                                        consecutiveFailures = 0;

                                        await RateLimiter.AcquireHierarchyAsync(bytesToWrite, limiters, cancellationToken);

                                        if (bytesToWrite < bytesRead || segment.CurrentOffset > segment.EndOffset)
                                            break;
                                    }
                                }
                                finally
                                {
                                    ArrayPool<byte>.Shared.Return(rentedBuffer);
                                }

                                if (segment.IsComplete)
                                {
                                    segment.Status = SegmentStatus.Completed;
                                    break;
                                }

                                // Short read before reaching EndOffset: treat as retryable transient failure
                                if (segment.CurrentOffset == bytesAtAttemptStart)
                                    consecutiveFailures++;
                                else
                                    consecutiveFailures = 0;

                                if (consecutiveFailures > _options.MaxRetriesPerSegment)
                                    throw new IOException($"Segment {segment.Index} stalled after {consecutiveFailures} retries.");
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (ValidatorMismatchException)
                            {
                                throw;
                            }
                            catch (HttpRequestException hex) when (hex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Unauthorized)
                            {
                                throw;
                            }
                            catch (Exception)
                            {
                                if (segment.CurrentOffset > bytesAtAttemptStart)
                                {
                                    consecutiveFailures = 1;
                                }
                                else
                                {
                                    consecutiveFailures++;
                                }

                                // Bench mirror temporarily if multiple URLs available
                                if (candidateUrls.Count > 1 && segment.CurrentOffset == bytesAtAttemptStart)
                                {
                                    benchedUrls[url] = DateTimeOffset.UtcNow.AddSeconds(15);
                                }

                                if (consecutiveFailures > _options.MaxRetriesPerSegment)
                                {
                                    // If another worker can still take it over, mark paused and bail if over cap
                                    segment.Status = SegmentStatus.Failed;
                                    throw;
                                }

                                double backoffSec = Math.Min(30.0, 0.5 * Math.Pow(2, consecutiveFailures - 1));
                                double jitter = Random.Shared.NextDouble() * 0.35 * backoffSec;
                                await Task.Delay(TimeSpan.FromSeconds(backoffSec + jitter), cancellationToken);
                            }
                        }

                        if (segment.IsComplete)
                        {
                            segment.Status = SegmentStatus.Completed;
                        }
                        else if (cancellationToken.IsCancellationRequested)
                        {
                            segment.Status = SegmentStatus.Paused;
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref activeWorkers);
                        task.ActiveConnections = Volatile.Read(ref activeWorkers);
                    }
                }
            }, cancellationToken));
        }

        await Task.WhenAll(workerTasks);

        // Flush data to disk BEFORE claiming completion
        RandomAccess.FlushToDisk(fileHandle);

        if (task.Segments.Any(s => !s.IsComplete))
        {
            throw new IOException("One or more segments did not complete.");
        }
    }

    private async Task DownloadSingleStreamAsync(DownloadTask task, SpeedCalculator speedCalculator, CancellationToken cancellationToken)
    {
        var partPath = task.IncompleteFilePath;
        var segment = task.Segments.FirstOrDefault() ?? new DownloadSegment
        {
            Index = 0,
            StartOffset = 0,
            EndOffset = task.TotalBytes > 0 ? task.TotalBytes - 1 : -1,
            CurrentOffset = 0,
            Status = SegmentStatus.Pending,
            TempFilePath = partPath
        };

        if (task.Segments.Count == 0)
            task.Segments.Add(segment);

        long startingOffset = (File.Exists(partPath) && segment.CurrentOffset > 0 && task.SupportsRange)
            ? segment.CurrentOffset
            : 0;

        FileMode fileMode = startingOffset > 0 ? FileMode.Open : FileMode.Create;
        var limiters = GetLimiterHierarchy(task);

        await using var fileStream = new FileStream(
            partPath,
            fileMode,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: _options.BufferSize,
            useAsync: true);

        if (startingOffset > 0)
        {
            fileStream.Seek(startingOffset, SeekOrigin.Begin);
        }

        segment.Status = SegmentStatus.Downloading;
        task.ActiveConnections = 1;

        var url = task.FinalUrl ?? task.Url;
        using var request = CreateRequest(HttpMethod.Get, url, task);
        if (startingOffset > 0 && task.SupportsRange)
        {
            request.Headers.Range = new RangeHeaderValue(startingOffset, null);
        }

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        byte[] rentedBuffer = ArrayPool<byte>.Shared.Rent(_options.BufferSize);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int bytesRead = await stream.ReadAsync(rentedBuffer.AsMemory(0, rentedBuffer.Length), cancellationToken);
                if (bytesRead == 0) break;

                await fileStream.WriteAsync(rentedBuffer.AsMemory(0, bytesRead), cancellationToken);
                segment.CurrentOffset += bytesRead;
                task.DownloadedBytes = segment.CurrentOffset;

                speedCalculator.AddSample(task.DownloadedBytes);
                await RateLimiter.AcquireHierarchyAsync(bytesRead, limiters, cancellationToken);
            }

            await fileStream.FlushAsync(cancellationToken);
            segment.Status = SegmentStatus.Completed;
        }
        finally
        {
            task.ActiveConnections = 0;
            ArrayPool<byte>.Shared.Return(rentedBuffer);
        }
    }

    private static List<string> BuildMirrorList(DownloadTask task)
    {
        var urls = new List<string>();
        if (!string.IsNullOrWhiteSpace(task.FinalUrl)) urls.Add(task.FinalUrl);
        if (!string.IsNullOrWhiteSpace(task.Url) && !urls.Contains(task.Url, StringComparer.OrdinalIgnoreCase))
            urls.Add(task.Url);

        if (task.Mirrors != null)
        {
            foreach (var m in task.Mirrors)
            {
                if (!string.IsNullOrWhiteSpace(m) && !urls.Contains(m.Trim(), StringComparer.OrdinalIgnoreCase))
                    urls.Add(m.Trim());
            }
        }

        return urls;
    }

    private HttpRequestMessage CreateRequest(HttpMethod defaultMethod, string url, DownloadTask? task)
    {
        var method = defaultMethod;
        if (defaultMethod == HttpMethod.Get && !string.IsNullOrWhiteSpace(task?.HttpMethod) &&
            task.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            method = HttpMethod.Post;
        }

        var request = new HttpRequestMessage(method, url);

        if (task != null)
        {
            if (!string.IsNullOrWhiteSpace(task.UserAgent))
                request.Headers.TryAddWithoutValidation("User-Agent", task.UserAgent);
            if (!string.IsNullOrWhiteSpace(task.Referer))
                request.Headers.TryAddWithoutValidation("Referer", task.Referer);
            if (!string.IsNullOrWhiteSpace(task.Cookies))
                request.Headers.TryAddWithoutValidation("Cookie", task.Cookies);

            if (task.Headers != null)
            {
                foreach (var kv in task.Headers)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value)) continue;
                    if (kv.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)
                        || kv.Key.Equals("Range", StringComparison.OrdinalIgnoreCase)
                        || kv.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        continue;
                    request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                }
            }

            if (method == HttpMethod.Post && !string.IsNullOrWhiteSpace(task.PostData))
            {
                request.Content = new StringContent(task.PostData, Encoding.UTF8, "application/x-www-form-urlencoded");
            }
        }

        return request;
    }

    private async Task RunProgressReportingLoopAsync(DownloadTask task, SpeedCalculator speedCalculator, CancellationToken cancellationToken)
    {
        var intervalMs = Math.Max(300, _options.ProgressUpdateIntervalMs);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));
        double smoothedSpeed = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await timer.WaitForNextTickAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            task.RecalculateDownloadedBytes();
            speedCalculator.AddSample(task.DownloadedBytes);

            var rawSpeed = speedCalculator.CalculateSpeedBytesPerSec();
            smoothedSpeed = smoothedSpeed <= 0
                ? rawSpeed
                : (0.25 * rawSpeed) + (0.75 * smoothedSpeed);
            var eta = speedCalculator.CalculateEta(task.TotalBytes, task.DownloadedBytes, smoothedSpeed);

            task.SpeedBytesPerSec = smoothedSpeed;
            task.EstimatedTimeRemaining = eta;

            int activeSegments = task.Segments.Count(s => s.Status == SegmentStatus.Downloading);

            ProgressUpdated?.Invoke(this, new DownloadProgressEventArgs
            {
                TaskId = task.Id,
                DownloadedBytes = task.DownloadedBytes,
                TotalBytes = task.TotalBytes,
                ProgressPercentage = task.ProgressPercentage,
                SpeedBytesPerSec = smoothedSpeed,
                EstimatedTimeRemaining = eta,
                ActiveSegmentsCount = activeSegments
            });
        }
    }

    public int CalculateOptimalSegments(long totalBytes)
        => CalculateOptimalSegments(totalBytes, null);

    public int CalculateOptimalSegments(long totalBytes, string? url)
    {
        if (totalBytes <= 0) return 1;

        var targetMax = Math.Clamp(_options.DefaultSegments, 1, _options.MaxSegments);
        var targetMin = Math.Min(_options.MinSegments, targetMax);

        long minChunk = _options.MinChunkSizeBytes;
        if (totalBytes < minChunk) return 1;

        int chunks = (int)(totalBytes / minChunk);
        int optimal = Math.Clamp(chunks, targetMin, targetMax);

        if (!string.IsNullOrWhiteSpace(url))
        {
            optimal = _hostLimits.ClampConnections(url, optimal);
        }

        return optimal;
    }

    public static List<DownloadSegment> CreateSegments(long totalBytes, int segmentCount, string? tempFilePath = null)
    {
        var segments = new List<DownloadSegment>(segmentCount);
        long chunkSize = totalBytes / segmentCount;

        for (int i = 0; i < segmentCount; i++)
        {
            long start = i * chunkSize;
            long end = (i == segmentCount - 1) ? totalBytes - 1 : (i + 1) * chunkSize - 1;

            segments.Add(new DownloadSegment
            {
                Index = i,
                StartOffset = start,
                EndOffset = end,
                CurrentOffset = start,
                Status = SegmentStatus.Pending,
                TempFilePath = tempFilePath
            });
        }

        return segments;
    }

    private static string ExtractFileName(HttpResponseMessage? response, string url)
    {
        if (response != null && response.Content.Headers.ContentDisposition != null)
        {
            var cd = response.Content.Headers.ContentDisposition;
            if (!string.IsNullOrWhiteSpace(cd.FileNameStar))
                return cd.FileNameStar.Trim('\"', '\'');
            if (!string.IsNullOrWhiteSpace(cd.FileName))
                return cd.FileName.Trim('\"', '\'');
        }

        try
        {
            var uri = new Uri(url);
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            var name = Path.GetFileName(path);
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }
        catch { }

        return $"download_{Guid.NewGuid():N}.bin";
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
