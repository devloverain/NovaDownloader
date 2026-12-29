using System.Buffers;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using NovaDownloader.Core.Models;
using NovaDownloader.Core.Utils;

namespace NovaDownloader.Core.Engine;

/// <summary>
/// Lightweight managed FTP / FTPS (explicit TLS) downloader supporting
/// SIZE probing, PASV data connections, binary transfer, and REST offset resume.
/// </summary>
public sealed partial class FtpDownloader
{
    [GeneratedRegex(@"\((\d+),(\d+),(\d+),(\d+),(\d+),(\d+)\)")]
    private static partial Regex PasvRegex();

    public async Task DownloadAsync(
        DownloadTask task,
        RateLimiter? globalLimiter,
        CancellationToken cancellationToken = default)
    {
        var uri = new Uri(task.Url);
        bool useTls = uri.Scheme.Equals("ftps", StringComparison.OrdinalIgnoreCase);
        int port = uri.Port > 0 ? uri.Port : (useTls ? 990 : 21);
        string user = "anonymous";
        string pass = "anonymous@novadownloader.local";

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var split = uri.UserInfo.Split(':', 2);
            user = Uri.UnescapeDataString(split[0]);
            if (split.Length > 1) pass = Uri.UnescapeDataString(split[1]);
        }

        if (string.IsNullOrWhiteSpace(task.FileName))
        {
            task.FileName = FileUtils.SanitizeFileName(Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath)));
            if (string.IsNullOrWhiteSpace(task.FileName))
                task.FileName = $"ftp_download_{Guid.NewGuid():N}.bin";
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(task.DestinationPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var partPath = task.IncompleteFilePath;
        long resumeOffset = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

        using var controlClient = new TcpClient();
        await controlClient.ConnectAsync(uri.Host, port, cancellationToken);
        Stream controlStream = controlClient.GetStream();

        var reader = new StreamReader(controlStream, Encoding.ASCII, leaveOpen: true);
        var writer = new StreamWriter(controlStream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

        await ReadResponseAsync(reader, cancellationToken);

        if (useTls)
        {
            await writer.WriteLineAsync("AUTH TLS");
            var authResp = await ReadResponseAsync(reader, cancellationToken);
            if (authResp.StartsWith("234", StringComparison.Ordinal))
            {
                var ssl = new SslStream(controlStream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(uri.Host);
                controlStream = ssl;
                reader = new StreamReader(controlStream, Encoding.ASCII, leaveOpen: true);
                writer = new StreamWriter(controlStream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
            }
        }

        await writer.WriteLineAsync($"USER {user}");
        var userResp = await ReadResponseAsync(reader, cancellationToken);
        if (userResp.StartsWith("331", StringComparison.Ordinal))
        {
            await writer.WriteLineAsync($"PASS {pass}");
            var passResp = await ReadResponseAsync(reader, cancellationToken);
            if (!passResp.StartsWith("230", StringComparison.Ordinal))
                throw new IOException($"FTP authentication failed: {passResp}");
        }

        if (useTls)
        {
            await writer.WriteLineAsync("PBSZ 0");
            await ReadResponseAsync(reader, cancellationToken);
            await writer.WriteLineAsync("PROT P");
            await ReadResponseAsync(reader, cancellationToken);
        }

        await writer.WriteLineAsync("TYPE I");
        await ReadResponseAsync(reader, cancellationToken);

        var remotePath = Uri.UnescapeDataString(uri.AbsolutePath);
        await writer.WriteLineAsync($"SIZE {remotePath}");
        var sizeResp = await ReadResponseAsync(reader, cancellationToken);
        if (sizeResp.StartsWith("213 ", StringComparison.Ordinal) && long.TryParse(sizeResp[4..].Trim(), out var remoteSize))
        {
            task.TotalBytes = remoteSize;
            task.SupportsRange = true;
        }

        await writer.WriteLineAsync("PASV");
        var pasvResp = await ReadResponseAsync(reader, cancellationToken);
        var m = PasvRegex().Match(pasvResp);
        if (!m.Success)
            throw new IOException($"FTP PASV failed: {pasvResp}");

        string dataHost = $"{m.Groups[1].Value}.{m.Groups[2].Value}.{m.Groups[3].Value}.{m.Groups[4].Value}";
        int dataPort = (int.Parse(m.Groups[5].Value) * 256) + int.Parse(m.Groups[6].Value);

        using var dataClient = new TcpClient();
        await dataClient.ConnectAsync(dataHost, dataPort, cancellationToken);
        Stream dataStream = dataClient.GetStream();

        if (resumeOffset > 0 && (task.TotalBytes <= 0 || resumeOffset < task.TotalBytes))
        {
            await writer.WriteLineAsync($"REST {resumeOffset}");
            var restResp = await ReadResponseAsync(reader, cancellationToken);
            if (!restResp.StartsWith("350", StringComparison.Ordinal))
            {
                resumeOffset = 0;
            }
        }
        else if (resumeOffset >= task.TotalBytes && task.TotalBytes > 0)
        {
            resumeOffset = 0;
        }

        await writer.WriteLineAsync($"RETR {remotePath}");
        var retrResp = await ReadResponseAsync(reader, cancellationToken);
        if (!retrResp.StartsWith("150", StringComparison.Ordinal) && !retrResp.StartsWith("125", StringComparison.Ordinal))
            throw new IOException($"FTP RETR failed: {retrResp}");

        if (useTls)
        {
            var dataSsl = new SslStream(dataStream, leaveInnerStreamOpen: false);
            await dataSsl.AuthenticateAsClientAsync(uri.Host);
            dataStream = dataSsl;
        }

        task.Status = DownloadStatus.Downloading;
        task.ActiveConnections = 1;
        task.DownloadedBytes = resumeOffset;

        var speedCalc = new SpeedCalculator(3.0);
        await using var fileStream = new FileStream(
            partPath,
            resumeOffset > 0 ? FileMode.Open : FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            64 * 1024,
            useAsync: true);

        if (resumeOffset > 0)
            fileStream.Seek(resumeOffset, SeekOrigin.Begin);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long lastReport = Environment.TickCount64;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = await dataStream.ReadAsync(buffer, cancellationToken);
                if (read == 0) break;

                await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                task.DownloadedBytes += read;
                speedCalc.AddSample(task.DownloadedBytes);

                if (globalLimiter != null && globalLimiter.BytesPerSecond > 0)
                    await globalLimiter.AcquireAsync(read, cancellationToken);

                if (Environment.TickCount64 - lastReport >= 350)
                {
                    lastReport = Environment.TickCount64;
                    var speed = speedCalc.CalculateSpeedBytesPerSec();
                    task.SpeedBytesPerSec = speed;
                    task.EstimatedTimeRemaining = speedCalc.CalculateEta(task.TotalBytes, task.DownloadedBytes, speed);
                }
            }

            await fileStream.FlushAsync(cancellationToken);
        }
        finally
        {
            task.ActiveConnections = 0;
            ArrayPool<byte>.Shared.Return(buffer);
        }

        try
        {
            await ReadResponseAsync(reader, cancellationToken);
            await writer.WriteLineAsync("QUIT");
        }
        catch { }

        if (File.Exists(partPath))
            File.Move(partPath, task.DestinationPath, overwrite: true);

        if (File.Exists(task.DestinationPath))
        {
            var len = new FileInfo(task.DestinationPath).Length;
            task.TotalBytes = len;
            task.DownloadedBytes = len;
        }

        task.SpeedBytesPerSec = 0;
        task.EstimatedTimeRemaining = TimeSpan.Zero;
        task.CompletedAt = DateTimeOffset.UtcNow;
        task.Status = DownloadStatus.Completed;
    }

    private static async Task<string> ReadResponseAsync(StreamReader reader, CancellationToken ct)
    {
        var sb = new StringBuilder();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct) ?? throw new EndOfStreamException("FTP server closed connection.");
            sb.AppendLine(line);
            if (line.Length >= 4 && char.IsDigit(line[0]) && char.IsDigit(line[1]) && char.IsDigit(line[2]) && line[3] == ' ')
                return line;
            if (line.Length == 3 && char.IsDigit(line[0]) && char.IsDigit(line[1]) && char.IsDigit(line[2]))
                return line;
        }
    }
}
