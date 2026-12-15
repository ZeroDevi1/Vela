using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vela.Data;

/// <summary>
/// 偏好设置的键值存储（对应 macOS 的 UserDefaults）：扁平的「键 → JSON 值」，落盘为一个 JSON 文件，键名与 macOS 版一致。
/// 修改即时写盘。线程安全（内部加锁）；写盘失败不抛出，原因记录在 <see cref="LastError"/>，内存中的值仍然生效。
/// </summary>
public sealed class PreferencesStore : Vela.Core.IPreferenceStore
{
    private readonly string? _filePath;
    private readonly Lock _gate = new();
    private readonly JsonObject _values;

    /// <summary>最近一次读取或写盘失败的原因；成功写盘后清除。</summary>
    public string? LastError { get; private set; }

    /// <param name="filePath">偏好文件的绝对路径；null 时只保存在内存（测试用）。</param>
    public PreferencesStore(string? filePath)
    {
        _filePath = filePath;
        _values = Load();
    }

    /// <summary>读取值；键不存在或类型不符时返回 <paramref name="fallback"/>。</summary>
    public T Get<T>(string key, T fallback)
    {
        lock (_gate)
        {
            return _values[key] is JsonValue value && value.TryGetValue<T>(out var result) ? result : fallback;
        }
    }

    /// <summary>读取字符串；键不存在或不是字符串时为 null。</summary>
    public string? GetString(string key)
    {
        lock (_gate)
        {
            return _values[key] is JsonValue value && value.TryGetValue<string>(out var result) ? result : null;
        }
    }

    public void Set<T>(string key, T value)
    {
        lock (_gate)
        {
            _values[key] = JsonValue.Create(value);
            Save();
        }
    }

    /// <summary>批量写入多项偏好并仅执行一次落盘，减少窗口关闭等场景下的同步磁盘 I/O。</summary>
    public void SetMany(params (string Key, object? Value)[] entries)
    {
        if (entries.Length == 0) return;
        lock (_gate)
        {
            foreach (var (key, value) in entries)
            {
                _values[key] = JsonValue.Create(value);
            }
            Save();
        }
    }

    public void Remove(string key)
    {
        lock (_gate)
        {
            if (_values.Remove(key)) Save();
        }
    }

    /// <summary>文件不存在视为空；内容损坏时从空开始并记录原因（下次写入会覆盖损坏的文件）。</summary>
    private JsonObject Load()
    {
        if (_filePath is null || !File.Exists(_filePath)) return [];
        try
        {
            return JsonNode.Parse(File.ReadAllBytes(_filePath)) as JsonObject ?? [];
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            LastError = error.Message;
            return [];
        }
    }

    private void Save()
    {
        if (_filePath is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temporary = _filePath + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(_values, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, _filePath, overwrite: true);
            LastError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LastError = error.Message;
        }
    }
}
