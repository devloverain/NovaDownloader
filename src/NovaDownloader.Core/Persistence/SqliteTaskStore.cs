using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using NovaDownloader.Core.Models;

namespace NovaDownloader.Core.Persistence;

/// <summary>
/// Crash-safe SQLite (WAL mode) storage for download tasks and resumable segment state.
/// Automatically migrates legacy downloads.json on first open.
/// </summary>
public sealed class SqliteTaskStore : IDisposable
{
    private readonly string _connectionString;
    private readonly Lock _dbLock = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string DatabasePath { get; }

    public SqliteTaskStore(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);
        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private void InitializeSchema()
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;

                CREATE TABLE IF NOT EXISTS downloads (
                    id TEXT PRIMARY KEY NOT NULL,
                    url TEXT NOT NULL,
                    file_name TEXT NOT NULL,
                    status TEXT NOT NULL,
                    queue_id TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    payload_json TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_downloads_status ON downloads(status);
                CREATE INDEX IF NOT EXISTS idx_downloads_queue ON downloads(queue_id);
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public List<DownloadTask> LoadAll(string? legacyJsonPath = null)
    {
        var tasks = new List<DownloadTask>();

        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT payload_json FROM downloads ORDER BY created_at ASC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                try
                {
                    var json = reader.GetString(0);
                    var task = JsonSerializer.Deserialize<DownloadTask>(json, JsonOptions);
                    if (task != null)
                        tasks.Add(task);
                }
                catch { }
            }
        }

        // Auto-migrate legacy downloads.json if SQLite DB is empty
        if (tasks.Count == 0 && !string.IsNullOrWhiteSpace(legacyJsonPath) && File.Exists(legacyJsonPath))
        {
            try
            {
                var json = File.ReadAllText(legacyJsonPath);
                var legacy = JsonSerializer.Deserialize<List<DownloadTask>>(json, JsonOptions);
                if (legacy is { Count: > 0 })
                {
                    SaveAll(legacy);
                    tasks.AddRange(legacy);
                }
            }
            catch { }
        }

        return tasks;
    }

    public void SaveAll(IReadOnlyCollection<DownloadTask> tasks)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();

            using (var deleteCmd = conn.CreateCommand())
            {
                deleteCmd.Transaction = tx;
                deleteCmd.CommandText = "DELETE FROM downloads;";
                deleteCmd.ExecuteNonQuery();
            }

            using var insertCmd = conn.CreateCommand();
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT INTO downloads (id, url, file_name, status, queue_id, created_at, payload_json)
                VALUES ($id, $url, $file_name, $status, $queue_id, $created_at, $payload_json);
                """;

            var pId = insertCmd.Parameters.Add("$id", SqliteType.Text);
            var pUrl = insertCmd.Parameters.Add("$url", SqliteType.Text);
            var pFile = insertCmd.Parameters.Add("$file_name", SqliteType.Text);
            var pStatus = insertCmd.Parameters.Add("$status", SqliteType.Text);
            var pQueue = insertCmd.Parameters.Add("$queue_id", SqliteType.Text);
            var pCreated = insertCmd.Parameters.Add("$created_at", SqliteType.Text);
            var pPayload = insertCmd.Parameters.Add("$payload_json", SqliteType.Text);

            foreach (var task in tasks)
            {
                pId.Value = task.Id.ToString("D");
                pUrl.Value = task.Url ?? string.Empty;
                pFile.Value = task.FileName ?? string.Empty;
                pStatus.Value = task.Status.ToString();
                pQueue.Value = task.QueueId;
                pCreated.Value = task.CreatedAt.ToString("O");
                pPayload.Value = JsonSerializer.Serialize(task, JsonOptions);
                insertCmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
