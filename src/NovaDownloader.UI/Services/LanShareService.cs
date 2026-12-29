using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NovaDownloader.UI.Services;

/// <summary>
/// Lightweight LAN file &amp; text share server (no cloud, no account).
/// Devices on the same Wi-Fi can open the shown URL in any browser or LocalSend-style workflow
/// to download shared files or send text/files directly to this PC.
/// </summary>
public sealed class LanShareService : IDisposable
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly List<string> _sharedFiles = [];
    private string _sharedText = string.Empty;
    private string _receiveDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "NovaShare");

    public int Port { get; private set; } = 53318;
    public bool IsRunning => _cts is { IsCancellationRequested: false };
    public string ShareUrl => $"http://{GetLocalIpAddress()}:{Port}/";
    public event Action<string>? LogMessage;

    public void SetSharedFiles(IEnumerable<string> files)
    {
        lock (_sharedFiles)
        {
            _sharedFiles.Clear();
            _sharedFiles.AddRange(files.Where(File.Exists));
        }
    }

    public void SetSharedText(string text) => _sharedText = text ?? string.Empty;

    public void SetReceiveDirectory(string folder)
    {
        if (!string.IsNullOrWhiteSpace(folder))
            _receiveDirectory = folder;
    }

    public void Start(int port = 53318)
    {
        if (IsRunning) return;
        Port = port;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        LogMessage?.Invoke($"LAN Share live at {ShareUrl}");
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
        LogMessage?.Invoke("LAN Share stopped.");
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
                var headerBytes = new MemoryStream();
                var buf = new byte[1];
                int crlfCount = 0;
                while (headerBytes.Length < 16384 && await stream.ReadAsync(buf, ct) == 1)
                {
                    headerBytes.WriteByte(buf[0]);
                    if (buf[0] == '\n')
                    {
                        var arr = headerBytes.GetBuffer();
                        var len = (int)headerBytes.Length;
                        if (len >= 4 && arr[len - 4] == '\r' && arr[len - 3] == '\n' && arr[len - 2] == '\r' && arr[len - 1] == '\n')
                            break;
                        if (++crlfCount > 128) break;
                    }
                }

                var headerText = Encoding.UTF8.GetString(headerBytes.ToArray());
                var firstLine = headerText.Split("\r\n", 2)[0];
                var parts = firstLine.Split(' ');
                if (parts.Length < 2) return;

                var method = parts[0];
                var rawPath = parts[1];

                if (method == "GET" && rawPath.StartsWith("/file/", StringComparison.Ordinal))
                {
                    if (int.TryParse(rawPath[6..], out int idx))
                    {
                        string? filePath = null;
                        lock (_sharedFiles)
                        {
                            if (idx >= 0 && idx < _sharedFiles.Count)
                                filePath = _sharedFiles[idx];
                        }

                        if (filePath != null && File.Exists(filePath))
                        {
                            var fi = new FileInfo(filePath);
                            var headers = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {fi.Length}\r\nContent-Disposition: attachment; filename=\"{fi.Name}\"\r\nConnection: close\r\n\r\n";
                            await stream.WriteAsync(Encoding.UTF8.GetBytes(headers), ct);
                            await using var fs = File.OpenRead(filePath);
                            await fs.CopyToAsync(stream, ct);
                            LogMessage?.Invoke($"Sent '{fi.Name}' to LAN device.");
                            return;
                        }
                    }
                }

                if (method == "POST" && rawPath.StartsWith("/text", StringComparison.Ordinal))
                {
                    long contentLength = ParseContentLength(headerText);
                    if (contentLength > 0 && contentLength < 1024 * 1024)
                    {
                        var body = new byte[contentLength];
                        int readTotal = 0;
                        while (readTotal < contentLength)
                        {
                            int r = await stream.ReadAsync(body.AsMemory(readTotal), ct);
                            if (r == 0) break;
                            readTotal += r;
                        }
                        var msg = Uri.UnescapeDataString(Encoding.UTF8.GetString(body, 0, readTotal).Replace("text=", "").Replace('+', ' '));
                        Directory.CreateDirectory(_receiveDirectory);
                        var outFile = Path.Combine(_receiveDirectory, $"received_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
                        await File.WriteAllTextAsync(outFile, msg, ct);
                        LogMessage?.Invoke($"Received text snippet -> {Path.GetFileName(outFile)}");
                    }
                }

                var html = BuildIndexHtml();
                var bodyBytes = Encoding.UTF8.GetBytes(html);
                var resp = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(resp), ct);
                await stream.WriteAsync(bodyBytes, ct);
            }
            catch { }
        }
    }

    private string BuildIndexHtml()
    {
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>");
        sb.Append("<title>NovaDownloader LAN Share</title>");
        sb.Append("<style>body{font-family:system-ui;background:#14161D;color:#F1F5F9;max-width:640px;margin:24px auto;padding:16px}a{color:#22D3EE;display:block;padding:8px 0}textarea{width:100%;height:80px;background:#1B1E28;color:#fff;border:1px solid #353B4E;border-radius:6px;padding:8px}button{background:#0891B2;color:#fff;border:0;padding:8px 14px;border-radius:6px;margin-top:8px;cursor:pointer}</style></head><body>");
        sb.Append("<h2>NovaDownloader LAN Share</h2>");

        if (!string.IsNullOrWhiteSpace(_sharedText))
        {
            sb.Append("<h3>Shared Text</h3><pre style='background:#1B1E28;padding:10px;border-radius:6px;white-space:pre-wrap'>");
            sb.Append(WebUtility.HtmlEncode(_sharedText));
            sb.Append("</pre>");
        }

        sb.Append("<h3>Shared Files</h3>");
        lock (_sharedFiles)
        {
            if (_sharedFiles.Count == 0)
                sb.Append("<p style='color:#94A3B8'>No files shared yet.</p>");
            for (int i = 0; i < _sharedFiles.Count; i++)
            {
                var name = WebUtility.HtmlEncode(Path.GetFileName(_sharedFiles[i]));
                sb.Append($"<a href='/file/{i}'>⬇ {name}</a>");
            }
        }

        sb.Append("<h3>Send Text to PC</h3><form method='POST' action='/text'><textarea name='text' placeholder='Paste text or URL...'></textarea><button type='submit'>Send</button></form>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static long ParseContentLength(string headers)
    {
        foreach (var line in headers.Split("\r\n"))
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(line[15..].Trim(), out var len))
                return len;
        }
        return 0;
    }

    public static string GetLocalIpAddress()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            socket.Connect("8.8.8.8", 65530);
            if (socket.LocalEndPoint is IPEndPoint ep)
                return ep.Address.ToString();
        }
        catch { }
        return "127.0.0.1";
    }

    public void Dispose() => Stop();
}
