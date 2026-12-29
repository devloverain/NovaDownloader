using System.Diagnostics;
using NovaDownloader.Media.Muxing;

namespace NovaDownloader.Media.Dash;

public sealed record DashDownloadResult(bool Success, string OutputPath, string? Error = null);

/// <summary>
/// Downloads MPEG-DASH (.mpd) video + audio representations in parallel and muxes them using FFmpeg.
/// </summary>
public sealed class DashStreamDownloader : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly DashParser _parser = new();
    private readonly FfmpegMuxer _muxer;

    public DashStreamDownloader(HttpClient? httpClient = null, string? ffmpegPath = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        _muxer = new FfmpegMuxer(ffmpegPath);
    }

    public async Task<DashDownloadResult> DownloadAsync(
        string mpdUrl,
        string outputPath,
        Dictionary<string, string>? headers = null,
        Action<int, int, long>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "NovaDash_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);

        try
        {
            using var req = CreateRequest(mpdUrl, headers);
            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            resp.EnsureSuccessStatusCode();
            var xml = await resp.Content.ReadAsStringAsync(cancellationToken);

            var manifest = _parser.Parse(xml, mpdUrl);
            var video = manifest.VideoRepresentations.FirstOrDefault();
            var audio = manifest.AudioRepresentations.FirstOrDefault();

            if (video == null && audio == null)
                return new DashDownloadResult(false, outputPath, "No video or audio streams found in MPD manifest.");

            int totalSegments = (video?.SegmentUrls.Count ?? (video?.DirectBaseUrl != null ? 1 : 0))
                              + (audio?.SegmentUrls.Count ?? (audio?.DirectBaseUrl != null ? 1 : 0));
            int completed = 0;
            long totalBytes = 0;

            string? videoFile = null;
            string? audioFile = null;

            if (video != null)
            {
                videoFile = Path.Combine(tempDir, "video.mp4");
                await DownloadRepresentationAsync(video, videoFile, headers, (b) =>
                {
                    var d = Interlocked.Increment(ref completed);
                    var bytes = Interlocked.Add(ref totalBytes, b);
                    onProgress?.Invoke(d, Math.Max(1, totalSegments), bytes);
                }, cancellationToken);
            }

            if (audio != null)
            {
                audioFile = Path.Combine(tempDir, "audio.m4a");
                await DownloadRepresentationAsync(audio, audioFile, headers, (b) =>
                {
                    var d = Interlocked.Increment(ref completed);
                    var bytes = Interlocked.Add(ref totalBytes, b);
                    onProgress?.Invoke(d, Math.Max(1, totalSegments), bytes);
                }, cancellationToken);
            }

            var outDir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

            if (videoFile != null && audioFile != null)
            {
                await MuxWithFfmpegAsync(videoFile, audioFile, outputPath, cancellationToken);
            }
            else
            {
                File.Move(videoFile ?? audioFile!, outputPath, overwrite: true);
            }

            return new DashDownloadResult(true, outputPath);
        }
        catch (Exception ex)
        {
            return new DashDownloadResult(false, outputPath, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private async Task DownloadRepresentationAsync(
        DashRepresentation rep,
        string destFile,
        Dictionary<string, string>? headers,
        Action<long> onChunkDone,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(rep.DirectBaseUrl))
        {
            using var req = CreateRequest(rep.DirectBaseUrl, headers);
            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            await using var fs = File.Create(destFile);
            await resp.Content.CopyToAsync(fs, ct);
            onChunkDone(fs.Length);
            return;
        }

        await using var outStream = File.Create(destFile);
        if (!string.IsNullOrWhiteSpace(rep.InitUrl))
        {
            using var initReq = CreateRequest(rep.InitUrl, headers);
            using var initResp = await _httpClient.SendAsync(initReq, ct);
            initResp.EnsureSuccessStatusCode();
            var bytes = await initResp.Content.ReadAsByteArrayAsync(ct);
            await outStream.WriteAsync(bytes, ct);
        }

        foreach (var segUrl in rep.SegmentUrls)
        {
            ct.ThrowIfCancellationRequested();
            using var segReq = CreateRequest(segUrl, headers);
            using var segResp = await _httpClient.SendAsync(segReq, ct);
            segResp.EnsureSuccessStatusCode();
            var data = await segResp.Content.ReadAsByteArrayAsync(ct);
            await outStream.WriteAsync(data, ct);
            onChunkDone(data.Length);
        }
    }

    private static async Task MuxWithFfmpegAsync(string videoPath, string audioPath, string outputPath, CancellationToken ct)
    {
        var ffmpeg = FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg))
            throw new FileNotFoundException("ffmpeg.exe is required to mux DASH video and audio streams.");

        var psi = new ProcessStartInfo(ffmpeg, $"-y -i \"{videoPath}\" -i \"{audioPath}\" -c copy \"{outputPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg.");
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode != 0)
        {
            var err = await proc.StandardError.ReadToEndAsync(ct);
            throw new IOException($"ffmpeg mux failed ({proc.ExitCode}): {err}");
        }
    }

    private static string? FindFfmpeg()
    {
        var baseLocal = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "ffmpeg.exe");
        if (File.Exists(baseLocal)) return baseLocal;
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaDownloader", "Tools", "ffmpeg.exe");
        if (File.Exists(appData)) return appData;
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator);
        foreach (var p in paths)
        {
            var c = Path.Combine(p.Trim(), "ffmpeg.exe");
            if (File.Exists(c)) return c;
        }
        return null;
    }

    private static HttpRequestMessage CreateRequest(string url, Dictionary<string, string>? headers)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (headers != null)
        {
            foreach (var kv in headers)
                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }
        return req;
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
