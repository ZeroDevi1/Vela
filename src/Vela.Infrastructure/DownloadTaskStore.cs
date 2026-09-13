using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>下载任务独立 SQLite 存储；版本检查与乐观并发避免旧回调覆盖暂停或取消后的状态。</summary>
public sealed class DownloadTaskStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { RespectRequiredConstructorParameters = true };
    private readonly string _connectionString;

    public DownloadTaskStore(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("下载记录目录必须为绝对路径。", nameof(directory));
        Directory.CreateDirectory(directory);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "downloads.db"), Pooling = false }.ToString();
    }

    /// <summary>仅初始化 schema，不自动重置运行任务；恢复调度必须在取得应用下载调度器独占权后进行。</summary>
    public Task InitializeAsync() => Task.Run(() =>
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(command.ExecuteScalar());
        if (version > 4) throw new InvalidDataException("下载数据库版本高于当前客户端。");
        if (version == 0)
        {
            command.CommandText = "CREATE TABLE tasks (id TEXT PRIMARY KEY, revision INTEGER NOT NULL, metadata TEXT NOT NULL); PRAGMA user_version=1;";
            command.ExecuteNonQuery();
        }
        if (version < 2)
        {
            command.CommandText = "CREATE TABLE preferences (id INTEGER PRIMARY KEY CHECK(id=1), concurrency INTEGER NOT NULL CHECK(concurrency BETWEEN 1 AND 10)); INSERT INTO preferences VALUES (1,1); PRAGMA user_version=2;";
            command.ExecuteNonQuery();
        }
        if (version < 3)
        {
            command.CommandText = "ALTER TABLE preferences ADD COLUMN directory TEXT NULL; PRAGMA user_version=3;";
            command.ExecuteNonQuery();
        }
        if (version < 4)
        {
            command.CommandText = "ALTER TABLE preferences ADD COLUMN wifi_only INTEGER NOT NULL DEFAULT 0 CHECK(wifi_only IN (0,1)); ALTER TABLE preferences ADD COLUMN allow_metered INTEGER NOT NULL DEFAULT 1 CHECK(allow_metered IN (0,1)); PRAGMA user_version=4;";
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    });

    public Task<int> ReadConcurrencyAsync() => Task.Run(() =>
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT concurrency FROM preferences WHERE id=1";
        if (command.ExecuteScalar() is not long value || value is < 1 or > 10)
            throw new InvalidDataException("下载并发偏好无效。");
        return (int)value;
    });

    public Task SaveConcurrencyAsync(int value)
    {
        if (value is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(value));
        return Task.Run(() =>
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE preferences SET concurrency=$value WHERE id=1";
            command.Parameters.AddWithValue("$value", value);
            if (command.ExecuteNonQuery() != 1) throw new InvalidDataException("下载并发偏好记录缺失。");
        });
    }

    /// <summary>自选目录为空时使用应用存储；改变偏好不会移动既有任务。</summary>
    public Task<string?> ReadDirectoryAsync() => Task.Run(() =>
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT directory FROM preferences WHERE id=1";
        var raw = command.ExecuteScalar() ?? throw new InvalidDataException("下载目录偏好记录缺失。");
        if (raw is DBNull) return null;
        if (raw is not string value || !Path.IsPathFullyQualified(value)) throw new InvalidDataException("下载目录偏好无效。");
        return value;
    });

    public Task SaveDirectoryAsync(string? value)
    {
        if (value is not null && !Path.IsPathFullyQualified(value)) throw new ArgumentException("下载目录必须为绝对路径。");
        return Task.Run(() =>
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE preferences SET directory=$value WHERE id=1";
            command.Parameters.AddWithValue("$value", (object?)value ?? DBNull.Value);
            if (command.ExecuteNonQuery() != 1) throw new InvalidDataException("下载目录偏好记录缺失。");
        });
    }

    public Task<DownloadNetworkPolicy> ReadNetworkPolicyAsync() => Task.Run(() =>
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT wifi_only, allow_metered FROM preferences WHERE id=1";
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt64(0) is < 0 or > 1 || reader.GetInt64(1) is < 0 or > 1)
            throw new InvalidDataException("下载网络偏好无效。");
        return new DownloadNetworkPolicy(reader.GetInt64(0) == 1, reader.GetInt64(1) == 1);
    });

    public Task SaveNetworkPolicyAsync(DownloadNetworkPolicy policy) => Task.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(policy);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE preferences SET wifi_only=$wifi, allow_metered=$metered WHERE id=1";
        command.Parameters.AddWithValue("$wifi", policy.WifiOnly ? 1 : 0);
        command.Parameters.AddWithValue("$metered", policy.AllowMetered ? 1 : 0);
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException("下载网络偏好记录缺失。");
    });

    public Task<IReadOnlyList<DownloadTask>> ListAsync() => Task.Run<IReadOnlyList<DownloadTask>>(() =>
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, revision, metadata FROM tasks ORDER BY rowid";
        using var reader = command.ExecuteReader();
        var result = new List<DownloadTask>();
        while (reader.Read())
        {
            var task = JsonSerializer.Deserialize<DownloadTask>(reader.GetString(2), JsonOptions) ?? throw new InvalidDataException("下载记录为空。");
            task.Validate();
            if (task.Id.ToString("N") != reader.GetString(0) || task.Revision != reader.GetInt64(1))
                throw new InvalidDataException("下载记录身份或版本不一致。");
            result.Add(task);
        }
        return result.AsReadOnly();
    });

    /// <summary>事务保存整批新任务，任何重复 ID 或无效记录都不提交部分批次。</summary>
    public Task AddAsync(IReadOnlyList<DownloadTask> tasks)
    {
        var snapshot = tasks.ToArray();
        foreach (var task in snapshot)
        {
            task.Validate();
            if (task.Revision != 0 || task.State != DownloadTaskState.Queued || task.DownloadedBytes != 0 || task.OfflinePositionTicks != 0 || task.OfflinePlayed)
                throw new ArgumentException("新下载任务必须处于初始排队状态。");
        }
        return Task.Run(() =>
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            foreach (var task in snapshot)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "INSERT INTO tasks (id,revision,metadata) VALUES ($id,0,$metadata)";
                command.Parameters.AddWithValue("$id", task.Id.ToString("N"));
                command.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(task));
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        });
    }

    /// <summary>以 task.Revision 为预期版本原子保存并返回递增版本；记录不存在或并发变化时抛出，调用方须重新读取。</summary>
    public Task<DownloadTask> UpdateAsync(DownloadTask task)
    {
        task.Validate();
        var next = task with { Revision = checked(task.Revision + 1) };
        return Task.Run(() =>
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var read = connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = "SELECT metadata FROM tasks WHERE id=$id AND revision=$expected";
            read.Parameters.AddWithValue("$id", task.Id.ToString("N"));
            read.Parameters.AddWithValue("$expected", task.Revision);
            if (read.ExecuteScalar() is not string json) throw new InvalidOperationException("下载任务已变化，请刷新后重试。");
            var previous = JsonSerializer.Deserialize<DownloadTask>(json, JsonOptions) ?? throw new InvalidDataException("下载记录为空。");
            previous.Validate();
            // 重试也不能把旧分片重新绑定到其他账号、媒体版本或目录。
            var immutable = task with { State = previous.State, Revision = previous.Revision,
                DownloadedBytes = previous.DownloadedBytes, TotalBytes = previous.TotalBytes,
                EstimatedBytes = previous.EstimatedBytes, Extension = previous.Extension, Error = previous.Error,
                OfflinePositionTicks = previous.OfflinePositionTicks, OfflinePlayed = previous.OfflinePlayed };
            if (immutable != previous) throw new InvalidOperationException("下载任务身份与元数据不能原地替换，请创建新任务。");
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE tasks SET revision=$next, metadata=$metadata WHERE id=$id AND revision=$expected";
            command.Parameters.AddWithValue("$next", next.Revision);
            command.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(next));
            command.Parameters.AddWithValue("$id", task.Id.ToString("N"));
            command.Parameters.AddWithValue("$expected", task.Revision);
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("下载任务已变化，请刷新后重试。");
            transaction.Commit();
            return next;
        });
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    /// <summary>仅移除预期版本的已取消记录；调用方必须先完成本地文件清理，失败时不得调用。</summary>
    public Task RemoveAsync(DownloadTask task)
    {
        task.Validate();
        if (task.State != DownloadTaskState.Cancelled) throw new InvalidOperationException("删除前必须先停止任务。");
        return Task.Run(() =>
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM tasks WHERE id=$id AND revision=$revision";
            command.Parameters.AddWithValue("$id", task.Id.ToString("N"));
            command.Parameters.AddWithValue("$revision", task.Revision);
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("任务记录已变化，未移除记录。");
        });
    }
}
