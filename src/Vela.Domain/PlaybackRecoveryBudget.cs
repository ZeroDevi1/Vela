namespace Vela.Domain;

/// <summary>一次条目播放最多触发两次自动线路恢复；不重复使用本轮已加载失败的地址，更换条目后重置。</summary>
public sealed class PlaybackRecoveryBudget
{
    private string? _itemId;
    private int _attempts;
    private readonly HashSet<Uri> _failedAddresses = [];

    /// <summary>返回失败地址快照，调用方修改不能改变预算。</summary>
    public IReadOnlySet<Uri> FailedAddresses => new HashSet<Uri>(_failedAddresses);

    /// <summary>提交新的播放条目时调用；同条目的画质或线路重建不重置预算。</summary>
    public void SetItem(string itemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        if (_itemId == itemId) return;
        _itemId = itemId;
        _attempts = 0;
        _failedAddresses.Clear();
    }

    /// <summary>领取一次自动恢复；重复失败地址或已达两次上限时返回 false，不启动新的网络尝试。</summary>
    public bool TryBegin(string itemId, Uri failedAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        ArgumentNullException.ThrowIfNull(failedAddress);
        if (!failedAddress.IsAbsoluteUri) throw new ArgumentException("失败线路必须是绝对地址。", nameof(failedAddress));
        SetItem(itemId);
        if (_attempts >= 2 || !_failedAddresses.Add(failedAddress)) return false;
        _attempts++;
        return true;
    }
}
