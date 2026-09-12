using System.Text.Json;

namespace Vela.Infrastructure;

/// <summary>本机全部 Seerr 账号共用的分类显示偏好，默认值与 Android 相同，不包含凭据。</summary>
public sealed record SeerrDisplayPreferences(bool Studios = true, bool Networks = true);

public sealed class SeerrDisplayPreferencesStore
{
    private readonly string _path;
    public SeerrDisplayPreferencesStore(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("偏好路径必须为绝对路径。");
        _path = path;
    }
    /// <summary>仅缺文件返回默认值，损坏或未知版本报错并保留原文件。</summary>
    public async Task<SeerrDisplayPreferences> LoadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); byte[] bytes;
        try
        {
            if (new FileInfo(_path).Length > 4096) throw new InvalidDataException("Seerr 显示偏好过大。");
            bytes = await File.ReadAllBytesAsync(_path, token);
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
        using var json = JsonDocument.Parse(bytes); var root = json.RootElement;
        if (root.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("Seerr 显示偏好版本无效。");
        return new(root.GetProperty("studios").GetBoolean(), root.GetProperty("networks").GetBoolean());
    }
    /// <summary>原子替换；取消或失败保留旧偏好，调用方在成功后更新界面。</summary>
    public async Task SaveAsync(SeerrDisplayPreferences value, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(value); token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, studios = value.Studios, networks = value.Networks }), token);
            token.ThrowIfCancellationRequested(); File.Move(temporary, _path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
