using System.Security.Cryptography;
using System.Text;

namespace Vela.Data;

/// <summary>
/// 存放访问 token 等敏感字符串（对应 macOS 的 Keychain）：每个条目一个文件，内容用 DPAPI 按当前 Windows 用户加密，
/// 只在本机、本用户下可解密，不随文件复制迁移到其他设备。线程安全（每次操作独立读写文件）。
/// </summary>
public sealed class ProtectedDataStore
{
    private readonly string _directory;
    private readonly string _service;

    /// <param name="directory">凭据目录的绝对路径；首次写入时创建。</param>
    /// <param name="service">用途命名空间，参与文件名与加密熵；不同用途的同名条目互不可读。</param>
    public ProtectedDataStore(string directory, string service = "app.vela.tokens")
    {
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("凭据目录必须是绝对路径", nameof(directory));
        _directory = directory;
        _service = service;
    }

    /// <summary>读取条目；不存在时为 null。</summary>
    /// <exception cref="CryptographicException">文件损坏，或由其他 Windows 用户 / 其他设备写入。</exception>
    /// <exception cref="IOException">文件无法读取。</exception>
    public string? GetString(string account)
    {
        byte[] encrypted;
        try
        {
            encrypted = File.ReadAllBytes(PathFor(account));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        var clear = ProtectedData.Unprotect(encrypted, Entropy(account), DataProtectionScope.CurrentUser);
        try
        {
            return Encoding.UTF8.GetString(clear);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    /// <summary>写入或覆盖条目。先写临时文件再替换，中途失败不会留下半个凭据文件。</summary>
    /// <exception cref="IOException">目录或文件无法写入。</exception>
    public void Set(string account, string value)
    {
        var clear = Encoding.UTF8.GetBytes(value);
        byte[] encrypted;
        try
        {
            encrypted = ProtectedData.Protect(clear, Entropy(account), DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
        Directory.CreateDirectory(_directory);
        var path = PathFor(account);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, encrypted);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>删除条目；不存在时不报错。</summary>
    /// <exception cref="IOException">文件被占用等原因无法删除。</exception>
    public void Remove(string account)
    {
        try
        {
            File.Delete(PathFor(account));
        }
        catch (DirectoryNotFoundException)
        {
            // 目录尚未创建，等同于条目不存在。
        }
    }

    /// <summary>条目名可能含 <c>|</c> 等文件名非法字符，文件名用「用途 + 条目名」的 SHA-256。</summary>
    private string PathFor(string account) =>
        Path.Combine(_directory, Convert.ToHexStringLower(SHA256.HashData(Entropy(account))) + ".bin");

    private byte[] Entropy(string account) => Encoding.UTF8.GetBytes($"{_service}\n{account}");
}
