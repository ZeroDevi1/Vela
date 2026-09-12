using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.Infrastructure;

/// <summary>按媒体账号隔离的 DPAPI CurrentUser Seerr 配置；密码不进入存储，损坏文件保留并报错。</summary>
public sealed class SeerrConnectionStore
{
    private readonly string _directory;
    public SeerrConnectionStore(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("配置目录必须是绝对路径。");
        _directory = directory;
    }
    private string FilePath(Guid accountId)
    {
        if (accountId == Guid.Empty) throw new ArgumentException("账号标识无效。");
        return Path.Combine(_directory, $"{accountId:N}.bin");
    }
    private static byte[] Entropy(Guid accountId) => Encoding.UTF8.GetBytes($"Vela.Seerr.v1.{accountId:N}");
    public async Task<SeerrConnection?> LoadAsync(Guid accountId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = FilePath(accountId); byte[] encrypted;
        try
        {
            if (new FileInfo(path).Length > 65536) throw new InvalidDataException("Seerr 配置过大。");
            encrypted = await File.ReadAllBytesAsync(path, token);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var clear = ProtectedData.Unprotect(encrypted, Entropy(accountId), DataProtectionScope.CurrentUser);
        try
        {
            using var json = JsonDocument.Parse(clear); var root = json.RootElement;
            if (root.GetProperty("schema").GetInt32() != 1 || root.GetProperty("account").GetGuid() != accountId)
                throw new InvalidDataException("Seerr 配置身份或版本无效。");
            return new(accountId, root.GetProperty("address").GetString()!, root.GetProperty("userId").GetInt32(),
                root.GetProperty("userName").GetString()!, root.GetProperty("version").GetString()!, root.GetProperty("cookie").GetString()!,
                root.GetProperty("expires").ValueKind == JsonValueKind.Null ? null : root.GetProperty("expires").GetDateTimeOffset());
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    /// <summary>调用方先校验会话；取消或写入失败保留原配置，凭据与地址一起加密后原子替换。</summary>
    public async Task SaveAsync(SeerrConnection connection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = FilePath(connection.AccountId);
        var clear = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, account = connection.AccountId, address = connection.BaseUri.AbsoluteUri,
            userId = connection.UserId, userName = connection.UserName, version = connection.Version, cookie = connection.Cookie, expires = connection.Expires });
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(clear, Entropy(connection.AccountId), DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(clear); }
        Directory.CreateDirectory(_directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, encrypted, token); token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    /// <summary>仅删除对应账号的本地会话文件；不撤销服务端会话、不删除请求。</summary>
    public Task RemoveAsync(Guid accountId) => Task.Run(() =>
    {
        try { File.Delete(FilePath(accountId)); }
        catch (DirectoryNotFoundException) { /* 从未配置过 Seerr 时无需创建目录。 */ }
    });
}
