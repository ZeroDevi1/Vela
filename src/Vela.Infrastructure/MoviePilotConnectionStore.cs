using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.Infrastructure;

/// <summary>独立 DPAPI CurrentUser 文件同时保护 MoviePilot 地址、用户和令牌；密码与 OTP 不进入存储。</summary>
public sealed class MoviePilotConnectionStore
{
    private readonly string _path;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Vela.MoviePilot.v1");
    public MoviePilotConnectionStore(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("连接配置路径必须为绝对路径。", nameof(path));
        _path = path;
    }
    /// <summary>缺文件返回 null；损坏、解密失败或未知版本直接失败，保留原文件。</summary>
    public async Task<MoviePilotConnection?> LoadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] encrypted;
        try
        {
            if (new FileInfo(_path).Length > 65536) throw new InvalidDataException("MoviePilot 配置文件过大。");
            encrypted = await File.ReadAllBytesAsync(_path, token);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var clear = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            using var json = JsonDocument.Parse(clear); var root = json.RootElement;
            if (root.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("MoviePilot 配置版本无效。");
            return new(root.GetProperty("address").GetString()!, root.GetProperty("user").GetString()!, root.GetProperty("token").GetString()!, root.GetProperty("enabled").GetBoolean(),
                !root.TryGetProperty("syncRemoval", out var removal) || removal.GetBoolean());
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    /// <summary>先由调用方验证连接，再原子替换；取消或 I/O 失败保留旧文件。</summary>
    public async Task SaveAsync(MoviePilotConnection connection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var clear = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, address = connection.ApiUri.AbsoluteUri, user = connection.UserName, token = connection.Token, enabled = connection.Enabled, syncRemoval = connection.SyncRemoval });
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(clear); }
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, encrypted, token); token.ThrowIfCancellationRequested();
            File.Move(temporary, _path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    /// <summary>只移除本机保存的连接，不撤销服务端会话或删除订阅；文件不存在时成功。</summary>
    public Task RemoveAsync() => Task.Run(() => File.Delete(_path));
}
