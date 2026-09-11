using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.Infrastructure;

/// <summary>同一账号和书籍内容版本的本地续读信息，不含认证或服务器文件路径。</summary>
/// <param name="ContentHash">完整书籍的 SHA-256 十六进制摘要，用于识别内容替换。</param>
/// <param name="Page">成功渲染的零基章节或页码，非负。</param>
/// <param name="Scale">字号或图像倍率，范围 0.5–2。</param>
/// <param name="Dark">是否使用深色阅读主题。</param>
public sealed record ReadingProgress(string ContentHash, int Page, double Scale, bool Dark)
{
    /// <summary>各章节已显示的垂直滚动偏移，单位为原生 DIP 或 EPUB CSS 像素；非负有限值，旧记录缺省为空。</summary>
    public IReadOnlyDictionary<int, double> ChapterOffsets { get; init; } = new Dictionary<int, double>();
    /// <summary>图像书籍翻页方向：0 从左向右，1 从右向左，2 上下；旧记录默认 0。</summary>
    public int Direction { get; init; }
}

/// <summary>按账号与条目隔离续读记录，单个文件原子更新；损坏记录不会被静默覆盖。</summary>
public sealed class ReadingProgressStore
{
    /// <summary>当前账号及书籍唯一的配置文件路径。</summary>
    private readonly string _path;

    /// <summary>绑定独立续读记录，不执行文件读写。</summary>
    /// <param name="directory">应用续读目录的绝对路径。</param>
    /// <param name="accountId">本地账号稳定 ID，不能为 Empty。</param>
    /// <param name="itemId">当前服务器书籍 ID，只用于摘要，不拼接进文件路径。</param>
    public ReadingProgressStore(string directory, Guid accountId, string itemId)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("续读目录必须为绝对路径。", nameof(directory));
        if (accountId == Guid.Empty) throw new ArgumentException("续读账号无效。", nameof(accountId));
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(accountId.ToString("N") + ":" + itemId)));
        _path = Path.Combine(directory, key + ".json");
    }

    /// <summary>读取有效续读信息，首次阅读无文件时返回 null；损坏和权限错误直接抛出。</summary>
    /// <param name="token">阅读操作取消信号。</param>
    /// <returns>已校验的记录；文件不存在为 null。</returns>
    public async Task<ReadingProgress?> LoadAsync(CancellationToken token)
    {
        string json;
        try { json = await File.ReadAllTextAsync(_path, token); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var progress = JsonSerializer.Deserialize<ReadingProgress>(json) ?? throw new InvalidDataException("续读记录为空。");
        Validate(progress);
        return progress;
    }

    /// <summary>先写独占临时文件再替换当前书籍记录，失败保留旧记录并抛出。</summary>
    /// <param name="progress">本次成功渲染的位置和当前设置。</param>
    /// <param name="token">当前页面操作取消信号；取消不提交新记录。</param>
    /// <returns>原子替换完成后返回。</returns>
    public async Task SaveAsync(ReadingProgress progress, CancellationToken token)
    {
        Validate(progress);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(progress), token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, _path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>拒绝错误摘要、页码和倍率，避免损坏数据变为有效续读状态。</summary>
    /// <param name="progress">从文件读取或准备保存的记录。</param>
    private static void Validate(ReadingProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (progress.ContentHash is not { Length: 64 } || !progress.ContentHash.All(char.IsAsciiHexDigit) || progress.Page < 0 ||
            !double.IsFinite(progress.Scale) || progress.Scale is < 0.5 or > 2)
            throw new InvalidDataException("续读记录格式无效。");
        if (progress.Direction is < 0 or > 2 || progress.ChapterOffsets is null || progress.ChapterOffsets.Any(entry => entry.Key < 0 || !double.IsFinite(entry.Value) || entry.Value < 0))
            throw new InvalidDataException("章节滚动位置无效。");
    }
}
