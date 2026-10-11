using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vela.Core;
using Vela.Network;

namespace Vela.Data.Tests;

/// <summary>每个测试使用独立的临时目录，结束后删除。</summary>
public abstract class TemporaryDirectoryTest : IDisposable
{
    protected string Root { get; } = Path.Combine(Path.GetTempPath(), "vela-tests-" + Guid.NewGuid().ToString("N"));

    protected TemporaryDirectoryTest() => Directory.CreateDirectory(Root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(Root, recursive: true);
        GC.SuppressFinalize(this);
    }

    protected ServerStore NewStore() => new(
        new ClientIdentity("PC", "device-1", "1.0"), new ProtectedDataStore(Path.Combine(Root, "credentials")), Root);

    protected static SavedServer Server(string instance = "abc", string user = "1", params ServerLine[] lines) => new(
        instance, "Home", MediaServerKind.Jellyfin, "u", user,
        lines.Length > 0 ? lines : [new ServerLine("lan", "", new Uri("http://192.168.1.2:8096"))]);
}

public class ProtectedDataStoreTests : TemporaryDirectoryTest
{
    [Fact]
    public void RoundTripsAndRemoves()
    {
        var store = new ProtectedDataStore(Path.Combine(Root, "credentials"));
        Assert.Null(store.GetString("abc|1"));
        store.Set("abc|1", "token-值");
        Assert.Equal("token-值", store.GetString("abc|1"));
        store.Set("abc|1", "replaced");
        Assert.Equal("replaced", store.GetString("abc|1"));
        store.Remove("abc|1");
        Assert.Null(store.GetString("abc|1"));
        store.Remove("abc|1");
    }

    /// <summary>落盘内容是密文；不同用途的同名条目互不可读。</summary>
    [Fact]
    public void StoresCiphertextScopedByService()
    {
        var directory = Path.Combine(Root, "credentials");
        new ProtectedDataStore(directory).Set("a", "secret-token");
        var file = Assert.Single(Directory.GetFiles(directory));
        Assert.DoesNotContain("secret-token", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        Assert.Null(new ProtectedDataStore(directory, "other").GetString("a"));
    }
}

public class ServerStoreTests : TemporaryDirectoryTest
{
    [Fact]
    public void PersistsServersWithoutToken()
    {
        var store = NewStore();
        store.Upsert(Server(), "secret-token");
        Assert.Null(store.PersistenceError);
        Assert.DoesNotContain("secret-token", File.ReadAllText(Path.Combine(Root, "servers.json")));

        var reloaded = NewStore();
        var server = Assert.Single(reloaded.Servers);
        Assert.Equal("abc|1", server.Id);
        Assert.Equal("abc|1", reloaded.ActiveServerId);
        Assert.Equal(new Uri("http://192.168.1.2:8096"), server.BaseUrl);
        Assert.Equal(MediaServerKind.Jellyfin, server.Kind);
        Assert.Equal(new Uri("http://192.168.1.2:8096"), reloaded.Client(server).BaseUrl);
    }

    /// <summary>重新登录同一账号时保留用户已有的线路与偏好，只合并新地址。</summary>
    [Fact]
    public void ReLoginMergesNewLineAndKeepsPreferences()
    {
        var store = NewStore();
        store.Upsert(Server(), "t1");
        store.Update(store.Servers[0] with { Note = "客厅", IsPrivate = true });
        store.Upsert(Server(lines: new ServerLine("wan", "", new Uri("https://media.example.com"))), "t2");

        var server = Assert.Single(store.Servers);
        Assert.Equal(["lan", "wan"], server.Lines.Select(line => line.Id));
        Assert.Equal("lan", server.ActiveLineId);
        Assert.Equal("客厅", server.Note);
        Assert.True(server.IsPrivate);
    }

    [Fact]
    public void LineManagementKeepsAtLeastOneLine()
    {
        var store = NewStore();
        store.Upsert(Server(), "t");
        var id = store.Servers[0].Id;
        var wan = Assert.IsType<ServerLine>(store.AddLine(id, new Uri("https://media.example.com"), " 公网 "));
        Assert.Equal("公网", wan.Name);
        // 同一地址不重复添加。
        Assert.Equal(wan.Id, store.AddLine(id, new Uri("https://media.example.com"), "x")?.Id);

        store.SetActiveLine(id, wan.Id);
        store.RemoveLine(id, wan.Id);
        Assert.Equal("lan", store.Servers[0].ActiveLineId);
        store.RemoveLine(id, "lan");
        Assert.Single(store.Servers[0].Lines);
    }

    [Fact]
    public void RemovingActiveServerFallsBackAndDropsToken()
    {
        var store = NewStore();
        store.Upsert(Server("a"), "t-a");
        store.Upsert(Server("b"), "t-b");
        Assert.Equal("b|1", store.ActiveServer?.Id);
        store.Remove("b|1");
        Assert.Equal("a|1", store.ActiveServer?.Id);
        Assert.Equal(ApiErrorKind.Unauthorized, Assert.Throws<ApiException>(() => store.Client("b|1")).Kind);
    }

    /// <summary>token 缺失（凭据目录被清空）时要求重新登录，而不是带空 token 请求。</summary>
    [Fact]
    public void MissingTokenRequiresLogin()
    {
        var store = NewStore();
        store.Upsert(Server(), "t");
        Directory.Delete(Path.Combine(Root, "credentials"), recursive: true);
        Assert.Equal(ApiErrorKind.Unauthorized, Assert.Throws<ApiException>(() => store.Client(store.Servers[0])).Kind);
    }

    [Fact]
    public void CorruptFileIsReportedNotOverwritten()
    {
        File.WriteAllText(Path.Combine(Root, "servers.json"), "{ not json");
        var store = NewStore();
        Assert.Empty(store.Servers);
        Assert.NotNull(store.PersistenceError);
        Assert.Equal("{ not json", File.ReadAllText(Path.Combine(Root, "servers.json")));
    }
}

public class LegacyAccountMigrationTests : TemporaryDirectoryTest
{
    private string Legacy => Path.Combine(Root, "client");

    /// <summary>按旧版格式写入一条账号：元数据进 SQLite，token 以账号 Guid 为熵做 DPAPI 加密。</summary>
    private void WriteLegacyAccount(Guid id, object metadata, string? token)
    {
        Directory.CreateDirectory(Path.Combine(Legacy, "credentials"));
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Legacy, "accounts.db"), Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS accounts (id TEXT PRIMARY KEY, metadata TEXT NOT NULL, credential TEXT NOT NULL UNIQUE);
            INSERT INTO accounts (id, metadata, credential) VALUES ($id, $metadata, $credential);
            """;
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        command.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(metadata));
        command.Parameters.AddWithValue("$credential", $"{id:N}.bin");
        command.ExecuteNonQuery();
        if (token is null) return;
        File.WriteAllBytes(
            Path.Combine(Legacy, "credentials", $"{id:N}.bin"),
            ProtectedData.Protect(Encoding.UTF8.GetBytes(token), id.ToByteArray(), DataProtectionScope.CurrentUser));
    }

    [Fact]
    public void MigratesAccountsOnceAndKeepsLegacyFiles()
    {
        var first = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        WriteLegacyAccount(first, new
        {
            Id = first, BaseUri = "https://media.example.com/", Kind = 1, ServerId = "srv", ServerName = "Emby 家", UserId = "u1", UserName = "me",
            DeviceId = "old-device", Note = "", IsPrivate = true, AutoRouteEnabled = false,
            Lines = new object[]
            {
                new { Id = lineId, Name = "局域网", BaseUri = "http://192.168.1.5:8096/emby" },
                new { Id = Guid.NewGuid(), Name = "公网", BaseUri = "https://media.example.com/" }
            }
        }, "legacy-token");
        var broken = Guid.NewGuid();
        WriteLegacyAccount(broken, new { Id = broken, BaseUri = "http://nas:8096/", Kind = 0, ServerId = "srv2", ServerName = "坏账号", UserId = "u2", UserName = "x" }, null);

        var store = NewStore();
        var result = Assert.IsType<LegacyAccountMigration.Result>(LegacyAccountMigration.RunIfNeeded(store, Legacy));
        Assert.Equal(1, result.Migrated);
        Assert.Contains("坏账号", Assert.Single(result.Failures));

        var server = Assert.Single(store.Servers);
        Assert.Equal("srv|u1", server.Id);
        Assert.Equal(MediaServerKind.Emby, server.Kind);
        Assert.True(server.IsPrivate);
        Assert.False(server.AutoRouteEnabled);
        Assert.Null(server.Note);
        Assert.Equal(2, server.Lines.Count);
        Assert.Equal(new Uri("https://media.example.com/"), server.BaseUrl);
        Assert.Equal(new Uri("https://media.example.com/"), store.Client(server).BaseUrl);

        // 旧文件原样保留；第二次启动不再迁移。
        Assert.True(File.Exists(Path.Combine(Legacy, "accounts.db")));
        Assert.True(File.Exists(Path.Combine(Legacy, "credentials", $"{first:N}.bin")));
        Assert.Null(LegacyAccountMigration.RunIfNeeded(NewStore(), Legacy));
    }

    [Fact]
    public void NothingToMigrateWithoutLegacyDatabase()
    {
        var store = NewStore();
        Assert.Null(LegacyAccountMigration.RunIfNeeded(store, Legacy));
        Assert.False(store.HasPersistedState);
    }
}
