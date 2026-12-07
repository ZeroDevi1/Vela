using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vela.Core;

namespace Vela.Data;

/// <summary>
/// 把重做前客户端的账号（SQLite <c>accounts.db</c> + 每账号一个 DPAPI 凭据文件）一次性迁入 <see cref="ServerStore"/>。
/// 只读取旧文件，不修改也不删除，旧版本仍可回退使用。
/// </summary>
public static class LegacyAccountMigration
{
    /// <param name="Migrated">成功迁入的账号数。</param>
    /// <param name="Failures">未能迁入的账号及原因（旧数据损坏、凭据无法解密等），需要用户重新登录。</param>
    public sealed record Result(int Migrated, IReadOnlyList<string> Failures);

    /// <summary>旧账号元数据（<c>accounts.metadata</c> 列的 JSON）。字段名与旧版 <c>ServerAccount</c> 一致。</summary>
    private sealed record LegacyAccount
    {
        public sealed record LegacyLine(Guid Id, string? Name, Uri? BaseUri);

        public Guid Id { get; init; }
        public Uri? BaseUri { get; init; }
        /// <summary>旧枚举的数值：0 = Jellyfin，1 = Emby。</summary>
        public int Kind { get; init; }
        public string? ServerId { get; init; }
        public string? ServerName { get; init; }
        public string? UserId { get; init; }
        public string? UserName { get; init; }
        public string? Note { get; init; }
        public bool IsPrivate { get; init; }
        public List<LegacyLine>? Lines { get; init; }
        public bool AutoRouteEnabled { get; init; } = true;
    }

    /// <summary>
    /// 仅在新存储尚未保存过任何状态且旧账号库存在时执行；之后无论结果如何都会写出新的列表文件，因此只会运行一次。
    /// 须在界面线程调用（与 <see cref="ServerStore"/> 的约束相同）。
    /// </summary>
    /// <param name="legacyDirectory">旧客户端数据目录（含 <c>accounts.db</c> 与 <c>credentials</c>）。</param>
    /// <returns>没有执行迁移时为 null。</returns>
    public static Result? RunIfNeeded(ServerStore store, string legacyDirectory)
    {
        var database = Path.Combine(legacyDirectory, "accounts.db");
        if (store.HasPersistedState || !File.Exists(database)) return null;

        var migrated = 0;
        var failures = new List<string>();
        var activeId = (string?)null;
        try
        {
            foreach (var metadata in ReadMetadata(database))
            {
                try
                {
                    var (server, token) = Convert(metadata, legacyDirectory);
                    store.Upsert(server, token);
                    // 旧库按插入倒序读取，第一条是最近添加的账号，迁移后把它作为当前服务器。
                    activeId ??= server.Id;
                    migrated++;
                }
                catch (Exception error) when (error is JsonException or InvalidDataException or CryptographicException or IOException or UriFormatException)
                {
                    failures.Add(error.Message);
                }
            }
        }
        catch (SqliteException error)
        {
            failures.Add($"旧账号库无法读取：{error.Message}");
        }
        if (activeId is not null) store.Activate(activeId);
        // 即使没有迁入任何账号也落盘一次，作为「已处理过旧数据」的标记。
        store.Save();
        return new Result(migrated, failures);
    }

    private static List<string> ReadMetadata(string database)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT metadata FROM accounts ORDER BY rowid DESC";
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read()) rows.Add(reader.GetString(0));
        return rows;
    }

    /// <exception cref="InvalidDataException">缺少服务器身份、用户或地址。</exception>
    /// <exception cref="CryptographicException">凭据无法解密。</exception>
    /// <exception cref="IOException">凭据文件缺失或无法读取。</exception>
    private static (SavedServer Server, string Token) Convert(string metadata, string legacyDirectory)
    {
        var account = JsonSerializer.Deserialize<LegacyAccount>(metadata) ?? throw new InvalidDataException("旧账号数据为空");
        var label = account.ServerName ?? account.BaseUri?.Host ?? account.Id.ToString("N");
        if (string.IsNullOrEmpty(account.ServerId) || string.IsNullOrEmpty(account.UserId) || account.BaseUri is null)
        {
            throw new InvalidDataException($"旧账号「{label}」缺少服务器身份或地址，请重新登录");
        }

        // 旧账号未添加过线路时只有 BaseUri；有线路时 BaseUri 是当时的活动线路。
        var lines = (account.Lines ?? [])
            .Where(line => line.BaseUri is not null)
            .Select(line => new ServerLine(line.Id.ToString("D").ToUpperInvariant(), line.Name ?? "", line.BaseUri!))
            .ToList();
        if (lines.All(line => line.Url != account.BaseUri)) lines.Insert(0, ServerLine.Create(account.BaseUri));
        var server = new SavedServer(
            account.ServerId,
            account.ServerName ?? "",
            account.Kind == 1 ? MediaServerKind.Emby : MediaServerKind.Jellyfin,
            account.UserName ?? "",
            account.UserId,
            lines,
            string.IsNullOrWhiteSpace(account.Note) ? null : account.Note,
            lines.First(line => line.Url == account.BaseUri).Id,
            account.IsPrivate,
            account.AutoRouteEnabled);

        byte[] encrypted;
        try
        {
            encrypted = File.ReadAllBytes(Path.Combine(legacyDirectory, "credentials", $"{account.Id:N}.bin"));
        }
        catch (IOException error)
        {
            throw new IOException($"旧账号「{label}」的凭据文件无法读取，请重新登录", error);
        }
        byte[] clear;
        try
        {
            // 旧版以账号 Guid 的字节作为 DPAPI 熵。
            clear = ProtectedData.Unprotect(encrypted, account.Id.ToByteArray(), DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException error)
        {
            throw new CryptographicException($"旧账号「{label}」的凭据无法解密，请重新登录", error);
        }
        try
        {
            return (server, Encoding.UTF8.GetString(clear));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }
}
