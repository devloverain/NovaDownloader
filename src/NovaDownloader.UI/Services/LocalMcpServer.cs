using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NovaDownloader.Core.Queue;

namespace NovaDownloader.UI.Services;

/// <summary>
/// Optional loopback-only (127.0.0.1) HTTP JSON-RPC / REST server for AI agents (MCP) and CLI scripts.
/// Disabled by default; protected by a per-install bearer token.
/// </summary>
public sealed class LocalMcpServer : IDisposable
{
    private readonly IDownloadQueueManager _queueManager;
    private readonly Action<string>? _onAddUrl;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public bool IsRunning => _cts is { IsCancellationRequested: false };
    public int Port { get; private set; } = 47821;
    public string BearerToken { get; private set; } = string.Empty;

    public LocalMcpServer(IDownloadQueueManager queueManager, Action<string>? onAddUrl = null)
    {
        _queueManager = queueManager;
        _onAddUrl = onAddUrl;
    }

    public void Start(int port, string bearerToken)
    {
        Stop();
        Port = port > 0 ? port : 47821;
        BearerToken = string.IsNullOrWhiteSpace(bearerToken) ? Guid.NewGuid().ToString("N") : bearerToken;

        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Loopback, Port);
        _listener.Start();
        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        await using (var stream = client.GetStream())
        {
            try
            {
                var buffer = new byte[32768];
                int read = await stream.ReadAsync(buffer, ct);
                if (read <= 0) return;

                var request = Encoding.UTF8.GetString(buffer, 0, read);
                var split = request.Split("\r\n\r\n", 2);
                var headerBlock = split[0];
                var body = split.Length > 1 ? split[1] : string.Empty;

                if (!string.IsNullOrWhiteSpace(BearerToken)
                    && !headerBlock.Contains($"Bearer {BearerToken}", StringComparison.Ordinal))
                {
                    await WriteJsonAsync(stream, 401, "Unauthorized", new { error = "Invalid bearer token" }, ct);
                    return;
                }

                var firstLine = headerBlock.Split("\r\n", 2)[0];
                var parts = firstLine.Split(' ');
                var method = parts.Length > 0 ? parts[0] : "GET";
                var path = parts.Length > 1 ? parts[1] : "/";

                if (method == "GET" && path.StartsWith("/v1/downloads", StringComparison.OrdinalIgnoreCase))
                {
                    var items = _queueManager.Tasks.Select(t => new
                    {
                        id = t.Id,
                        fileName = t.FileName,
                        url = t.Url,
                        status = t.Status.ToString(),
                        progress = Math.Round(t.ProgressPercentage, 1),
                        totalBytes = t.TotalBytes,
                        downloadedBytes = t.DownloadedBytes,
                        speedBytesPerSec = Math.Round(t.SpeedBytesPerSec, 0)
                    });
                    await WriteJsonAsync(stream, 200, "OK", new { downloads = items }, ct);
                    return;
                }

                if (method == "POST" && path.StartsWith("/v1/downloads", StringComparison.OrdinalIgnoreCase))
                {
                    using var doc = JsonDocument.Parse(body);
                    var url = doc.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Missing 'url'" }, ct);
                        return;
                    }

                    _onAddUrl?.Invoke(url);
                    await WriteJsonAsync(stream, 200, "OK", new { status = "queued", url }, ct);
                    return;
                }

                await WriteJsonAsync(stream, 200, "OK", new
                {
                    name = "NovaDownloader Local MCP/CLI",
                    version = "1.3.0",
                    active = _queueManager.Tasks.Count(t => t.Status == Core.Models.DownloadStatus.Downloading),
                    total = _queueManager.Tasks.Count
                }, ct);
            }
            catch (Exception ex)
            {
                try { await WriteJsonAsync(stream, 500, "Error", new { error = ex.Message }, ct); } catch { }
            }
        }
    }

    private static async Task WriteJsonAsync(NetworkStream stream, int code, string reason, object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);
        var bytes = Encoding.UTF8.GetBytes(json);
        var header = $"HTTP/1.1 {code} {reason}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
        await stream.WriteAsync(bytes, ct);
    }

    public void Dispose() => Stop();
}
