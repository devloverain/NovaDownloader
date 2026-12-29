using System.Collections.Concurrent;
using MonoTorrent;
using MonoTorrent.Client;
using NovaDownloader.Core.Models;

namespace NovaDownloader.Core.Engine;

/// <summary>
/// Manages BitTorrent / magnet link downloads via MonoTorrent.
/// Syncs progress, download rate, ETA, and completion back into DownloadTask.
/// </summary>
public sealed class TorrentDownloader : IDisposable
{
    private ClientEngine? _engine;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, TorrentManager> _managers = new();

    private async Task<ClientEngine> GetEngineAsync()
    {
        if (_engine != null) return _engine;
        await _initLock.WaitAsync();
        try
        {
            if (_engine != null) return _engine;
            var settings = new EngineSettingsBuilder
            {
                AutoSaveLoadDhtCache = true,
                AutoSaveLoadFastResume = true
            }.ToSettings();
            _engine = new ClientEngine(settings);
            return _engine;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task DownloadAsync(
        DownloadTask task,
        Action<DownloadTask>? onUpdate = null,
        CancellationToken cancellationToken = default)
    {
        var engine = await GetEngineAsync();
        var saveDir = Path.GetDirectoryName(Path.GetFullPath(task.DestinationPath));
        if (string.IsNullOrWhiteSpace(saveDir))
            saveDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Directory.CreateDirectory(saveDir);

        TorrentManager? manager;
        if (!_managers.TryGetValue(task.Id, out manager))
        {
            if (task.Url.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            {
                var magnet = MagnetLink.Parse(task.Url);
                manager = await engine.AddAsync(magnet, saveDir);
                if (string.IsNullOrWhiteSpace(task.FileName) && !string.IsNullOrWhiteSpace(magnet.Name))
                    task.FileName = magnet.Name;
            }
            else if (File.Exists(task.Url))
            {
                var torrent = await Torrent.LoadAsync(task.Url);
                manager = await engine.AddAsync(torrent, saveDir);
                task.FileName = torrent.Name;
                task.TotalBytes = torrent.Size;
            }
            else
            {
                throw new InvalidOperationException("Unsupported torrent source. Use a magnet: URI or local .torrent file path.");
            }

            _managers[task.Id] = manager;
        }

        task.Status = DownloadStatus.Downloading;
        task.ErrorMessage = null;
        await manager.StartAsync();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(500, cancellationToken);

                if (manager.Torrent != null)
                {
                    if (task.TotalBytes <= 0)
                        task.TotalBytes = manager.Torrent.Size;
                    if (!string.IsNullOrWhiteSpace(manager.Torrent.Name))
                        task.FileName = manager.Torrent.Name;
                }

                var rate = manager.Monitor.DownloadRate;
                task.SpeedBytesPerSec = rate;
                if (task.TotalBytes > 0)
                {
                    task.DownloadedBytes = (long)Math.Clamp(manager.Progress / 100.0 * task.TotalBytes, 0, task.TotalBytes);
                    if (rate > 100 && task.DownloadedBytes < task.TotalBytes)
                    {
                        task.EstimatedTimeRemaining = TimeSpan.FromSeconds((task.TotalBytes - task.DownloadedBytes) / rate);
                    }
                    else
                    {
                        task.EstimatedTimeRemaining = null;
                    }
                }
                task.ActiveConnections = manager.OpenConnections;
                onUpdate?.Invoke(task);

                if (manager.State == TorrentState.Seeding || manager.Complete)
                {
                    task.DownloadedBytes = task.TotalBytes;
                    task.SpeedBytesPerSec = 0;
                    task.ActiveConnections = 0;
                    task.EstimatedTimeRemaining = TimeSpan.Zero;
                    task.CompletedAt = DateTimeOffset.UtcNow;
                    task.Status = DownloadStatus.Completed;
                    task.DestinationPath = manager.ContainingDirectory;
                    await manager.StopAsync();
                    _managers.TryRemove(task.Id, out _);
                    onUpdate?.Invoke(task);
                    return;
                }

                if (manager.State == TorrentState.Error)
                {
                    throw new IOException(manager.Error?.Reason.ToString() ?? "Torrent engine error.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            try { await manager.PauseAsync(); } catch { }
            task.SpeedBytesPerSec = 0;
            task.ActiveConnections = 0;
            task.EstimatedTimeRemaining = null;
            task.Status = DownloadStatus.Paused;
            onUpdate?.Invoke(task);
            throw;
        }
    }

    public async Task PauseAsync(Guid taskId)
    {
        if (_managers.TryGetValue(taskId, out var manager))
        {
            try { await manager.PauseAsync(); } catch { }
        }
    }

    public async Task RemoveAsync(Guid taskId)
    {
        if (_managers.TryRemove(taskId, out var manager) && _engine != null)
        {
            try
            {
                await manager.StopAsync();
                await _engine.RemoveAsync(manager);
            }
            catch { }
        }
    }

    public void Dispose()
    {
        if (_engine != null)
        {
            try { _engine.StopAllAsync().GetAwaiter().GetResult(); } catch { }
            _engine.Dispose();
            _engine = null;
        }
        _initLock.Dispose();
    }
}
