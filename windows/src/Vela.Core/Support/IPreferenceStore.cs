namespace Vela.Core;

/// <summary>偏好设置的键值存储抽象：扁平的「键 → 值」，修改即时持久化。实现须线程安全。</summary>
public interface IPreferenceStore
{
    /// <summary>读取值；键不存在或类型不符时返回 <paramref name="fallback"/>。</summary>
    T Get<T>(string key, T fallback);

    /// <summary>读取字符串；键不存在或不是字符串时为 null。</summary>
    string? GetString(string key);

    void Set<T>(string key, T value);
}
