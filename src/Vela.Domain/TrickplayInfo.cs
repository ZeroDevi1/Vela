namespace Vela.Domain;

/// <summary>某一媒体版本的预览图网格，单位与 Jellyfin Trickplay DTO 一致。</summary>
/// <param name="SourceId">所属媒体版本 ID，不能跨版本使用。</param>
/// <param name="Width">单帧宽度，像素。</param>
/// <param name="Height">单帧高度，像素。</param>
/// <param name="TileWidth">每张拼图的列数。</param>
/// <param name="TileHeight">每张拼图的行数。</param>
/// <param name="Interval">相邻帧间隔，毫秒。</param>
/// <param name="ThumbnailCount">总预览帧数，不是拼图数量。</param>
public sealed record TrickplayInfo(string SourceId, int Width, int Height, int TileWidth, int TileHeight, int Interval, int ThumbnailCount)
{
    /// <summary>匹配当前媒体版本，GUID 的带横线和紧凑格式视为同一身份。</summary>
    /// <param name="sourceId">当前明确选中的版本 ID，不允许用条目名称代替。</param>
    /// <returns>版本身份相同为 true，非 GUID ID 按原文精确比较。</returns>
    public bool MatchesSource(string sourceId) => Guid.TryParse(SourceId, out var expected) && Guid.TryParse(sourceId, out var actual)
        ? expected == actual : SourceId == sourceId;

    /// <summary>校验正数、帧尺寸与整张图片像素预算；格式损坏直接拒绝。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(SourceId) || Width is < 1 or > 2048 || Height is < 1 or > 2048 ||
            TileWidth is < 1 or > 100 || TileHeight is < 1 or > 100 || Interval < 1 || ThumbnailCount < 1 ||
            (long)Width * Height * TileWidth * TileHeight > 64_000_000)
            throw new InvalidDataException("预览图网格无效或超出大小限制。");
    }

    /// <summary>把媒体时间换算为拼图编号及帧像素位置，不让末尾访问不存在的帧。</summary>
    /// <param name="positionTicks">非负 100ns 媒体时间；超过末帧时使用最后一帧。</param>
    /// <returns>拼图编号与裁剪坐标，宽高取当前单帧尺寸。</returns>
    public (int Sheet, int X, int Y) Locate(long positionTicks)
    {
        Validate();
        ArgumentOutOfRangeException.ThrowIfNegative(positionTicks);
        var frame = Math.Min(positionTicks / TimeSpan.TicksPerMillisecond / Interval, ThumbnailCount - 1);
        var cells = TileWidth * TileHeight;
        var offset = (int)(frame % cells);
        return ((int)(frame / cells), offset % TileWidth * Width, offset / TileWidth * Height);
    }
}
