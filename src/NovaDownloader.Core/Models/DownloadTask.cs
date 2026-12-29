using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using NovaDownloader.Core.Utils;

namespace NovaDownloader.Core.Models;

public class DownloadTask : INotifyPropertyChanged
{
    private Guid _id = Guid.NewGuid();
    private string _url = string.Empty;
    private string _destinationPath = string.Empty;
    private string _fileName = string.Empty;
    private long _totalBytes;
    private long _downloadedBytes;
    private DownloadStatus _status = DownloadStatus.Pending;
    private List<DownloadSegment> _segments = [];
    private DateTimeOffset _createdAt = DateTimeOffset.UtcNow;
    private DateTimeOffset? _completedAt;
    private double _speedBytesPerSec;
    private TimeSpan? _estimatedTimeRemaining;
    private string? _errorMessage;
    private bool _supportsRange;
    private string? _description;
    private string? _quality;
    private string? _category;
    private string _queueId = "main";
    private string? _finalUrl;
    private string? _etag;
    private string? _lastModified;
    private string? _cookies;
    private string? _referer;
    private string? _userAgent;
    private string? _httpMethod;
    private string? _postData;
    private Dictionary<string, string>? _headers;
    private List<string>? _mirrors;
    private long _speedLimitBytesPerSec;
    private string? _expectedChecksum;
    private string? _checksumAlgorithm;
    private string? _actualChecksum;
    private bool? _checksumVerified;
    private string? _scanStatus;
    private int _activeConnections;

    public Guid Id
    {
        get => _id;
        set => SetField(ref _id, value);
    }

    public string Url
    {
        get => _url;
        set => SetField(ref _url, value);
    }

    public string DestinationPath
    {
        get => _destinationPath;
        set => SetField(ref _destinationPath, value);
    }

    public string FileName
    {
        get => _fileName;
        set => SetField(ref _fileName, value);
    }

    public long TotalBytes
    {
        get => _totalBytes;
        set
        {
            if (SetField(ref _totalBytes, value))
            {
                OnPropertyChanged(nameof(ProgressPercentage));
                OnPropertyChanged(nameof(FormattedTotalBytes));
            }
        }
    }

    public long DownloadedBytes
    {
        get => _downloadedBytes;
        set
        {
            if (SetField(ref _downloadedBytes, value))
            {
                OnPropertyChanged(nameof(ProgressPercentage));
                OnPropertyChanged(nameof(FormattedDownloadedBytes));
            }
        }
    }

    public DownloadStatus Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public List<DownloadSegment> Segments
    {
        get => _segments;
        set => SetField(ref _segments, value);
    }

    public DateTimeOffset CreatedAt
    {
        get => _createdAt;
        set => SetField(ref _createdAt, value);
    }

    public DateTimeOffset? CompletedAt
    {
        get => _completedAt;
        set => SetField(ref _completedAt, value);
    }

    public double SpeedBytesPerSec
    {
        get => _speedBytesPerSec;
        set
        {
            if (SetField(ref _speedBytesPerSec, value))
            {
                OnPropertyChanged(nameof(FormattedSpeed));
            }
        }
    }

    public TimeSpan? EstimatedTimeRemaining
    {
        get => _estimatedTimeRemaining;
        set
        {
            if (SetField(ref _estimatedTimeRemaining, value))
            {
                OnPropertyChanged(nameof(FormattedRemainingTime));
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set => SetField(ref _errorMessage, value);
    }

    public bool SupportsRange
    {
        get => _supportsRange;
        set => SetField(ref _supportsRange, value);
    }

    public string? Description
    {
        get => _description;
        set => SetField(ref _description, value);
    }

    public string? Quality
    {
        get => _quality;
        set => SetField(ref _quality, value);
    }

    public string? Category
    {
        get => _category;
        set => SetField(ref _category, value);
    }

    public string QueueId
    {
        get => string.IsNullOrWhiteSpace(_queueId) ? "main" : _queueId;
        set => SetField(ref _queueId, string.IsNullOrWhiteSpace(value) ? "main" : value);
    }

    [JsonIgnore]
    public double ProgressPercentage => TotalBytes > 0 
        ? Math.Clamp((double)DownloadedBytes / TotalBytes * 100.0, 0.0, 100.0) 
        : 0.0;

    [JsonIgnore]
    public string FormattedTotalBytes => FormatUtils.FormatBytes(TotalBytes);

    [JsonIgnore]
    public string FormattedDownloadedBytes => FormatUtils.FormatBytes(DownloadedBytes);

    [JsonIgnore]
    public string FormattedSpeed => FormatUtils.FormatSpeed(SpeedBytesPerSec);

    [JsonIgnore]
    public string FormattedRemainingTime => FormatUtils.FormatTimeSpan(EstimatedTimeRemaining);

    [JsonIgnore]
    public string FormattedLastTry => CreatedAt.ToLocalTime().ToString("h:mm tt");

    public bool IsExternalManaged { get; set; }

    public string? FinalUrl
    {
        get => _finalUrl;
        set => SetField(ref _finalUrl, value);
    }

    public string? ETag
    {
        get => _etag;
        set => SetField(ref _etag, value);
    }

    public string? LastModified
    {
        get => _lastModified;
        set => SetField(ref _lastModified, value);
    }

    public string? Cookies
    {
        get => _cookies;
        set => SetField(ref _cookies, value);
    }

    public string? Referer
    {
        get => _referer;
        set => SetField(ref _referer, value);
    }

    public string? UserAgent
    {
        get => _userAgent;
        set => SetField(ref _userAgent, value);
    }

    public string? HttpMethod
    {
        get => _httpMethod;
        set => SetField(ref _httpMethod, value);
    }

    public string? PostData
    {
        get => _postData;
        set => SetField(ref _postData, value);
    }

    public Dictionary<string, string>? Headers
    {
        get => _headers;
        set => SetField(ref _headers, value);
    }

    public List<string>? Mirrors
    {
        get => _mirrors;
        set => SetField(ref _mirrors, value);
    }

    public long SpeedLimitBytesPerSec
    {
        get => _speedLimitBytesPerSec;
        set => SetField(ref _speedLimitBytesPerSec, Math.Max(0, value));
    }

    public string? ExpectedChecksum
    {
        get => _expectedChecksum;
        set => SetField(ref _expectedChecksum, value);
    }

    public string? ChecksumAlgorithm
    {
        get => _checksumAlgorithm;
        set => SetField(ref _checksumAlgorithm, value);
    }

    public string? ActualChecksum
    {
        get => _actualChecksum;
        set => SetField(ref _actualChecksum, value);
    }

    public bool? ChecksumVerified
    {
        get => _checksumVerified;
        set => SetField(ref _checksumVerified, value);
    }

    public string? ScanStatus
    {
        get => _scanStatus;
        set => SetField(ref _scanStatus, value);
    }

    [JsonIgnore]
    public int ActiveConnections
    {
        get => _activeConnections;
        set => SetField(ref _activeConnections, value);
    }

    [JsonIgnore]
    public bool IsTorrent =>
        (!string.IsNullOrWhiteSpace(Url) && Url.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrWhiteSpace(Url) && Url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase));

    [JsonIgnore]
    public bool IsFtp =>
        !string.IsNullOrWhiteSpace(Url)
        && (Url.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase)
            || Url.StartsWith("ftps://", StringComparison.OrdinalIgnoreCase));

    [JsonIgnore]
    public string IncompleteFilePath => DestinationPath + ".novapart";

    public event PropertyChangedEventHandler? PropertyChanged;

    protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    public void RecalculateDownloadedBytes()
    {
        if (Segments.Count > 0)
        {
            DownloadedBytes = Segments.Sum(s => s.DownloadedBytes);
        }
    }
}
