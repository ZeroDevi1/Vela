using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.Infrastructure;

public enum TmdbCredentialKind { ApiKey, ReadAccessToken }

/// <summary>独立 TMDB 凭据，不可与媒体服务器令牌互换；ToString 不返回秘密。</summary>
public sealed class TmdbCredential
{
    public TmdbCredentialKind Kind { get; }
    internal string Secret { get; }
    public TmdbCredential(TmdbCredentialKind kind, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        secret = secret.Trim();
        if (!Enum.IsDefined(kind) || (kind == TmdbCredentialKind.ApiKey
            ? secret.Length != 32 || !secret.All(char.IsAsciiHexDigit)
            : secret.Length is < 32 or > 8192 || !secret.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')))
            throw new ArgumentException("TMDB 凭据格式无效。", nameof(secret));
        Kind = kind; Secret = secret;
    }
    public override string ToString() => "TMDB 凭据";
}

/// <summary>用 DPAPI CurrentUser 独立保护目录凭据；仅缺文件代表尚未配置，损坏数据不能静默覆盖。</summary>
public sealed class TmdbCredentialStore
{
    private readonly string _path;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Vela.TMDB.v1");
    public TmdbCredentialStore(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("凭据路径必须为绝对路径。", nameof(path));
        _path = path;
    }
    /// <summary>仅文件缺失返回 null；超过大小限制、DPAPI 解密或数据校验失败均传播，不覆盖现有文件。</summary>
    public async Task<TmdbCredential?> LoadAsync(CancellationToken token)
    {
        byte[] encrypted;
        try
        {
            if (new FileInfo(_path).Length > 32768) throw new InvalidDataException("目录凭据文件过大。");
            encrypted = await File.ReadAllBytesAsync(_path, token);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var clear = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            using var json = JsonDocument.Parse(clear);
            if (json.RootElement.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("未知目录凭据版本。");
            return new((TmdbCredentialKind)json.RootElement.GetProperty("kind").GetInt32(), json.RootElement.GetProperty("secret").GetString()!);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    /// <summary>调用方先用服务验证凭据；取消或写入失败保留旧文件，成功后原子替换。</summary>
    public async Task SaveAsync(TmdbCredential credential, CancellationToken token)
    {
        var clear = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, kind = (int)credential.Kind, secret = credential.Secret });
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(clear); }
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, encrypted, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, _path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    /// <summary>删除当前本地目录凭据；不存在时成功，权限或 I/O 错误传播，不操作媒体账号。</summary>
    public Task RemoveAsync() => Task.Run(() => File.Delete(_path));
}
