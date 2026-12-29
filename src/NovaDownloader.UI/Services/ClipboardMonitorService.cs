using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace NovaDownloader.UI.Services;

/// <summary>
/// Safely monitors the Windows clipboard for downloadable URLs, streams (.m3u8/.mpd),
/// magnet links, and supported video site URLs with deduplication.
/// </summary>
public sealed class ClipboardMonitorService : IDisposable
{
    private readonly DispatcherTimer _timer;
    private string _lastSeenText = string.Empty;
    private bool _enabled;

    public event Action<string>? UrlDetected;

    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (_enabled)
            {
                SeedCurrentClipboard();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        }
    }

    public ClipboardMonitorService()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _timer.Tick += OnTick;
    }

    private void SeedCurrentClipboard()
    {
        try
        {
            if (Clipboard.ContainsText())
                _lastSeenText = Clipboard.GetText().Trim();
        }
        catch { }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_enabled) return;

        try
        {
            if (!Clipboard.ContainsText()) return;
            var text = Clipboard.GetText().Trim();
            if (string.IsNullOrWhiteSpace(text) || text.Length > 2048 || text.Contains('\n')) return;
            if (string.Equals(text, _lastSeenText, StringComparison.Ordinal)) return;

            _lastSeenText = text;
            if (IsDownloadableUrl(text))
            {
                UrlDetected?.Invoke(text);
            }
        }
        catch
        {
            // Clipboard locked by another app; retry next tick
        }
    }

    public static bool IsDownloadableUrl(string text)
    {
        if (text.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme is not ("http" or "https" or "ftp" or "ftps"))
            return false;

        if (YtDlpService.IsSupportedVideoPage(text))
            return true;

        var ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        if (ext is ".m3u8" or ".mpd" or ".torrent"
            or ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".iso"
            or ".exe" or ".msi" or ".apk" or ".dmg" or ".deb" or ".rpm"
            or ".mp4" or ".mkv" or ".webm" or ".avi" or ".mov"
            or ".mp3" or ".flac" or ".wav" or ".m4a" or ".opus"
            or ".pdf" or ".docx" or ".xlsx" or ".pptx" or ".gguf" or ".safetensors")
        {
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        _timer.Stop();
    }
}
