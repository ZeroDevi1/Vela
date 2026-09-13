namespace Vela.App;

/// <summary>应用内唯一播放焦点；仅在 UI 线程调用。旧会话暂停失败时禁止转移，不关闭用户窗口。</summary>
internal static class PlaybackFocus
{
    private static object? _owner;
    private static Action? _suspend;

    public static bool Owns(object owner) => ReferenceEquals(_owner, owner);

    public static void Acquire(object owner, Action suspend)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(suspend);
        if (Owns(owner)) return;
        _suspend?.Invoke();
        _owner = owner;
        _suspend = suspend;
    }

    public static void Release(object owner)
    {
        // 迟到的关闭不能清除新窗口的所有权。
        if (!Owns(owner)) return;
        _owner = null;
        _suspend = null;
    }
}
