using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>界面主题选择，读取时校验枚举范围以识别配置损坏。</summary>
public enum UiTheme
{
    /// <summary>跟随 Windows 当前主题。</summary>
    System,
    /// <summary>参考图中的深色影院主题。</summary>
    Dark,
    /// <summary>适合明亮环境的浅色主题。</summary>
    Light
}

public enum UiLanguage { SimplifiedChinese, English }

/// <summary>不含账号或凭据的本地界面偏好。</summary>
/// <param name="Theme">主题；默认深色。</param>
/// <param name="ShowFeatured">首页是否显示带背景图的精选区，不改变服务端数据。</param>
/// <param name="Language">界面语言；旧配置缺省为简体中文。未迁移的文本仍保留原文。</param>
public sealed record UiPreferences(UiTheme Theme = UiTheme.Dark, bool ShowFeatured = true, UiLanguage Language = UiLanguage.SimplifiedChinese)
{
    /// <summary>以账号 GUID 和媒体库 ID 组成键，分别保存各库的排序字段和方向；旧配置默认为空。</summary>
    public Dictionary<string, LibrarySortPreference> LibrarySorts { get; init; } = new();
}

/// <summary>单个媒体库的持久排序，不包含分页或临时筛选。</summary>
/// <param name="Sort">服务端排序字段。</param>
/// <param name="Descending">true 表示降序。</param>
public sealed record LibrarySortPreference(MediaSort Sort, bool Descending);

/// <summary>以原子文件替换保存小型界面偏好；读写失败直接向 UI 报告。</summary>
public sealed class UiPreferencesStore
{
    /// <summary>应用专属偏好文件的绝对路径，不与账号数据库混用。</summary>
    private readonly string _path;

    /// <summary>绑定独立配置文件；不读取、创建或修改文件。</summary>
    /// <param name="path">偏好 JSON 文件绝对路径。</param>
    public UiPreferencesStore(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("偏好路径必须为绝对路径。", nameof(path));
        _path = path;
    }

    /// <summary>读取用户偏好；仅在首次使用、文件不存在时返回默认值。</summary>
    /// <returns>有效配置；损坏、未知主题/语言或 I/O 错误直接抛出，不静默覆盖原文件。</returns>
    public async Task<UiPreferences> LoadAsync()
    {
        string json;
        // 仅首次使用的缺文件返回默认值，访问被拒等读取错误必须保留失败。
        try { json = await File.ReadAllTextAsync(_path); }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
        var value = JsonSerializer.Deserialize<UiPreferences>(json)
            ?? throw new InvalidDataException("界面偏好文件为空。");
        Validate(value);
        return value;
    }

    /// <summary>先写独立临时文件，再替换目标；UI 应在返回成功后应用新设置。</summary>
    /// <param name="value">已经明确选择的完整偏好对象，不包含敏感数据。</param>
    /// <returns>文件替换成功后完成；写入失败保留原文件并抛出异常。</returns>
    public async Task SaveAsync(UiPreferences value)
    {
        Validate(value);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(value));
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            // 删除仅属于本次写入的临时文件；清理失败也必须暴露。
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <summary>拒绝未知主题或语言枚举，避免损坏配置被误认为有效偏好。</summary>
    /// <param name="value">待读取或保存的配置对象。</param>
    private static void Validate(UiPreferences value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.LibrarySorts is null || value.LibrarySorts.Any(entry => string.IsNullOrWhiteSpace(entry.Key) || entry.Value is null || !Enum.IsDefined(entry.Value.Sort)))
            throw new InvalidDataException("媒体库排序配置无效。");
        if (!Enum.IsDefined(value.Theme)) throw new InvalidDataException("界面主题配置无效。");
        if (!Enum.IsDefined(value.Language)) throw new InvalidDataException("界面语言配置无效。");
    }
}
