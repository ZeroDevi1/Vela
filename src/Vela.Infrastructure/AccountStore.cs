using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>SQLite 保存账号元数据，独立文件使用 DPAPI CurrentUser 保存令牌；不存密码。</summary>
public sealed partial class AccountStore
{
    /// <summary>应用私有数据目录；调用方应使用当前 Windows 用户的 LocalApplicationData。</summary>
    private readonly string _directory;
    /// <summary>连接字符串由结构化构建器生成，路径不能注入 SQLite 参数。</summary>
    private readonly string _connectionString;

    /// <summary>准备本地存储位置，不访问网络；创建目录失败直接报告。</summary>
    /// <param name="directory">应用专属绝对路径，测试必须使用独立临时目录。</param>
    public AccountStore(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("账号目录必须是绝对路径。", nameof(directory));
        _directory = directory;
        Directory.CreateDirectory(Path.Combine(directory, "credentials"));
        _connectionString = new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(directory, "accounts.db"), Pooling = false }.ToString();
    }

    /// <summary>事务创建首版 schema；高于支持版本时拒绝写入，避免新数据库被旧程序破坏。</summary>
    /// <returns>完成初始化；SQL 或版本错误向调用方传播。</returns>
    public async Task InitializeAsync()
    {
        // SQLite 同步 I/O 在后台执行；事务使 schema 与版本号一起提交。
        await Task.Run(() =>
        {
            using var connection = Open();
            using var version = connection.CreateCommand();
            version.CommandText = "PRAGMA user_version";
            var schema = Convert.ToInt32(version.ExecuteScalar());
            if (schema > 1) throw new InvalidDataException("账号数据库版本高于当前客户端，请使用更新版本。");
            if (schema == 1) return;
            using var transaction = connection.BeginTransaction();
            using var create = connection.CreateCommand();
            create.Transaction = transaction;
            create.CommandText = "CREATE TABLE accounts (id TEXT PRIMARY KEY, metadata TEXT NOT NULL, credential TEXT NOT NULL UNIQUE); PRAGMA user_version=1;";
            create.ExecuteNonQuery();
            transaction.Commit();
        });
    }

    /// <summary>读取账号列表，不自动解密或认定令牌有效；损坏数据直接报告，禁止悄悄丢账号。</summary>
    /// <returns>保存的账号集合；没有账号时返回空集合。</returns>
    public Task<IReadOnlyList<ServerAccount>> ListAsync() => Task.Run<IReadOnlyList<ServerAccount>>(() =>
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT metadata FROM accounts ORDER BY rowid DESC";
        using var reader = command.ExecuteReader();
        var accounts = new List<ServerAccount>();
        while (reader.Read()) accounts.Add(JsonSerializer.Deserialize<ServerAccount>(reader.GetString(0))
            ?? throw new InvalidDataException("账号元数据损坏。"));
        return accounts;
    });

    /// <summary>先落盘独立受保护凭据再事务插入新账号；失败清理本次文件并保留原错误。</summary>
    /// <param name="account">登录成功后的新独立账号，不能复用现有 ID。</param>
    /// <param name="token">非空访问令牌，只以 DPAPI 密文写盘。</param>
    /// <returns>两处存储均成功后完成；失败不会提交假账号。</returns>
    public Task SaveNewAsync(ServerAccount account, string token) => Task.Run(() =>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var filename = $"{account.Id:N}.bin";
        var path = CredentialPath(filename);
        var clear = Encoding.UTF8.GetBytes(token);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(clear, account.Id.ToByteArray(), DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(clear); }
        var created = false;
        try
        {
            // CreateNew 防止同 ID 的并发保存覆盖已有凭据；写入/flush 失败同样清理本次半文件。
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(encrypted);
                file.Flush(true);
            }
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO accounts (id,metadata,credential) VALUES ($id,$metadata,$credential)";
            command.Parameters.AddWithValue("$id", account.Id.ToString("N"));
            command.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(account));
            command.Parameters.AddWithValue("$credential", filename);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        catch (Exception original)
        {
            if (!created) throw;
            // 清理失败也必须可见，不能吞掉产生孤立凭据的事实。
            try { File.Delete(path); }
            catch (Exception cleanup) { throw new AggregateException("账号保存及凭据清理均失败。", original, cleanup); }
            throw;
        }
    });

    /// <summary>解密指定账号令牌；凭据缺失、损坏或其他 Windows 用户访问时明确要求重新登录。</summary>
    /// <param name="accountId">保存的独立账号 ID。</param>
    /// <returns>内存中的明文令牌；调用方不得记录或导出。</returns>
    public Task<string> ReadTokenAsync(Guid accountId) => Task.Run(() =>
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT credential FROM accounts WHERE id=$id";
        command.Parameters.AddWithValue("$id", accountId.ToString("N"));
        var filename = command.ExecuteScalar() as string ?? throw new InvalidDataException("账号不存在，请重新登录。");
        var encrypted = File.ReadAllBytes(CredentialPath(filename));
        var clear = ProtectedData.Unprotect(encrypted, accountId.ToByteArray(), DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    });

    /// <summary>只修改本地账号备注与私密标记；服务器身份、线路与令牌保持原值。</summary>
    /// <param name="accountId">现有独立账号 ID，缺失时拒绝更新。</param>
    /// <param name="note">本地显示备注，允许空字符串，最多 100 个字符。</param>
    /// <param name="isPrivate">是否从后续跨服聚合中排除。</param>
    /// <returns>事务提交后的最新账号；失败抛异常，不产生新账号或替换凭据。</returns>
    public Task<ServerAccount> UpdatePresentationAsync(Guid accountId, string note, bool isPrivate) => Task.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(note);
        if (note.Length > 100) throw new ArgumentException("账号备注不能超过 100 个字符。", nameof(note));
        // 从同一事务读取身份，再定点更新展示字段，避免把过时 UI 对象覆盖到存储。
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT metadata FROM accounts WHERE id=$id";
        read.Parameters.AddWithValue("$id", accountId.ToString("N"));
        var json = read.ExecuteScalar() as string ?? throw new InvalidDataException("账号不存在。");
        var current = JsonSerializer.Deserialize<ServerAccount>(json) ?? throw new InvalidDataException("账号数据损坏。");
        var updated = current with { Note = note.Trim(), IsPrivate = isPrivate };
        using var write = connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText = "UPDATE accounts SET metadata=$metadata WHERE id=$id";
        write.Parameters.AddWithValue("$id", accountId.ToString("N"));
        write.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(updated));
        if (write.ExecuteNonQuery() != 1) throw new InvalidDataException("账号更新未完成。");
        transaction.Commit();
        return updated;
    });

    /// <summary>先删除元数据，再删除凭据；凭据删除失败明确报告，账号不会被自动恢复。</summary>
    /// <param name="accountId">用户明确移除的本地账号，不影响服务端用户。</param>
    /// <returns>本地账号及令牌均移除后完成。</returns>
    public Task RemoveAsync(Guid accountId) => Task.Run(() =>
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM accounts WHERE id=$id";
        command.Parameters.AddWithValue("$id", accountId.ToString("N"));
        command.ExecuteNonQuery();
        File.Delete(CredentialPath($"{accountId:N}.bin"));
    });

    /// <summary>解析凭据引用，拒绝数据库中的目录穿越及非标准文件名。</summary>
    /// <param name="filename">SQLite 中保存的 GUID.bin 引用。</param>
    /// <returns>位于专属凭据目录内的绝对路径；非法引用抛异常。</returns>
    private string CredentialPath(string filename)
    {
        if (!filename.EndsWith(".bin", StringComparison.Ordinal) ||
            !Guid.TryParseExact(filename[..^4], "N", out _))
            throw new InvalidDataException("凭据引用格式损坏，请重新登录。");
        return Path.Combine(_directory, "credentials", filename);
    }

    /// <summary>打开一次短生命周期 SQLite 连接；调用方负责释放，打开失败抛异常。</summary>
    /// <returns>已经打开的连接。</returns>
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }
}
