using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>本机用户确认的 Bangumi → 类型/TMDB 编号关联；不修改订阅或媒体服务器元数据。</summary>
public sealed class BangumiMappingStore
{
    private static readonly SemaphoreSlim Gate = new(1);
    private readonly string _path;
    public BangumiMappingStore(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("关联文件路径必须是绝对路径。");
        _path = path;
    }
    public async Task<CatalogIdentity?> FindAsync(int subjectId, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(subjectId);
        await Gate.WaitAsync(token);
        try { return (await ReadAsync(token)).GetValueOrDefault(subjectId); }
        finally { Gate.Release(); }
    }
    public async Task SetAsync(int subjectId, CatalogIdentity? identity, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(subjectId);
        await Gate.WaitAsync(token);
        try
        {
            var rows = await ReadAsync(token);
            if (identity is null) rows.Remove(subjectId); else rows[subjectId] = new(identity.MediaType, identity.TmdbId);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, mappings = rows.Select(row => new { subjectId = row.Key, type = row.Value.MediaType.ToString(), tmdbId = row.Value.TmdbId }) });
            if (bytes.Length > 1048576) throw new InvalidDataException("关联数量超出本机存储限制。");
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { await File.WriteAllBytesAsync(temporary, bytes, token); token.ThrowIfCancellationRequested(); File.Move(temporary, _path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { Gate.Release(); }
    }
    private async Task<Dictionary<int, CatalogIdentity>> ReadAsync(CancellationToken token)
    {
        byte[] bytes;
        try
        {
            if (new FileInfo(_path).Length > 1048576) throw new InvalidDataException("关联文件过大。");
            bytes = await File.ReadAllBytesAsync(_path, token);
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        using var json = JsonDocument.Parse(bytes);
        if (json.RootElement.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("关联版本无效。");
        var result = new Dictionary<int, CatalogIdentity>();
        foreach (var row in json.RootElement.GetProperty("mappings").EnumerateArray())
        {
            var id = row.GetProperty("subjectId").GetInt32();
            if (id <= 0 || !Enum.TryParse<CatalogMediaType>(row.GetProperty("type").GetString(), out var type) || !Enum.IsDefined(type)) throw new InvalidDataException("关联身份无效。");
            result.Add(id, new(type, row.GetProperty("tmdbId").GetInt32()));
        }
        return result;
    }
}
