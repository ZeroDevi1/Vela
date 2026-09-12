using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>保存非敏感发现布局；仅文件缺失使用默认，损坏文件不自动覆盖。</summary>
public sealed class CatalogLayoutStore
{
    private readonly string _path;
    public CatalogLayoutStore(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("目录布局路径必须是绝对路径。", nameof(path));
        _path = path;
    }
    public async Task<CatalogLayout> LoadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] bytes;
        try
        {
            if (new FileInfo(_path).Length > 16384) throw new InvalidDataException("目录布局文件过大。");
            bytes = await File.ReadAllBytesAsync(_path, token);
        }
        catch (FileNotFoundException) { return CatalogLayout.Default; }
        catch (DirectoryNotFoundException) { return CatalogLayout.Default; }
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        if (root.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("目录布局版本无效。");
        return new(Read(root.GetProperty("order")), Read(root.GetProperty("hidden")));
    }
    public async Task SaveAsync(CatalogLayout layout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, order = layout.Order.Select(value => value.ToString()), hidden = layout.Hidden.Select(value => value.ToString()) });
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, _path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static IEnumerable<CatalogShelf> Read(JsonElement array) => array.EnumerateArray().Select(element =>
        Enum.TryParse<CatalogShelf>(element.GetString(), out var value) && Enum.IsDefined(value) ? value : throw new InvalidDataException("未知目录分区。"));
}
