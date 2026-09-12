using System.Globalization;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>浏览与详情均使用的元数据字段集合，缺失字段保持未知。</summary>
    private const string MetadataFields = "Overview,OriginalTitle,Genres,Tags,Taglines,Studios,People,ProviderIds,MediaSources,MediaStreams,Chapters,"
        + "DateCreated,PremiereDate,CommunityRating,CriticRating,OfficialRating,ChildCount,SeriesId,SeriesName,SeasonId,SeasonName,"
        + "IndexNumber,ParentIndexNumber,CollectionType,Album,AlbumId,Artists,Status,Path";

    /// <summary>解析详情与条目扩展字段；格式错误直接抛出，不能把坏字段默认为有效空值。</summary>
    /// <param name="item">当前用户权限下的条目 JSON。</param>
    /// <returns>不依赖 JSON 文档生命周期、且不含服务端文件路径的元数据。</returns>
    private static MediaMetadata ReadMetadata(JsonElement item) => new()
    {
        OriginalTitle = Text(item, "OriginalTitle"), Taglines = Strings(item, "Taglines"),
        Genres = Strings(item, "Genres"), Tags = Strings(item, "Tags"),
        Studios = Elements(item, "Studios").Select(studio => Text(studio, "Name")).Where(name => name.Length > 0).ToArray(),
        People = Elements(item, "People").Select(person => new MediaPerson(OptionalText(person, "Id"),
            Text(person, "Name"), Text(person, "Role"), Text(person, "Type"), OptionalText(person, "PrimaryImageTag"))).ToArray(),
        Versions = Elements(item, "MediaSources").Select(ReadVersion).ToArray(),
        Streams = Elements(item, "MediaStreams").Select(ReadStream).ToArray(),
        Chapters = Elements(item, "Chapters").Select(chapter => new MediaChapter(Text(chapter, "Name"),
            NonNegative(Number(chapter, "StartPositionTicks") ?? throw new InvalidDataException("章节缺少位置。")), OptionalText(chapter, "ImageTag"), Text(chapter, "MarkerType"))).ToArray(),
        ProviderIds = ReadProviderIds(item), PremiereDate = Date(item, "PremiereDate"), DateCreated = Date(item, "DateCreated"),
        CommunityRating = Decimal(item, "CommunityRating"), CriticRating = Decimal(item, "CriticRating"),
        OfficialRating = Text(item, "OfficialRating"), IndexNumber = Integer(item, "IndexNumber"),
        IndexNumberEnd = Integer(item, "IndexNumberEnd"),
        ParentIndexNumber = Integer(item, "ParentIndexNumber"), SeriesId = OptionalText(item, "SeriesId"),
        SeriesPrimaryImageTag = OptionalText(item, "SeriesPrimaryImageTag"),
        SeriesName = Text(item, "SeriesName"), SeasonId = OptionalText(item, "SeasonId"), SeasonName = Text(item, "SeasonName"),
        CollectionType = Text(item, "CollectionType"), ChildCount = Integer(item, "ChildCount"), Status = Text(item, "Status"),
        Album = Text(item, "Album"), AlbumId = OptionalText(item, "AlbumId"), Artists = Strings(item, "Artists"),
        BookFormat = Text(item, "Type") == "Book" ? ReadBookFormat(item) : "", Trickplay = ReadTrickplay(item)
    };

    /// <summary>解析版本 ID 到分辨率网格的嵌套字典，保留来源边界。</summary>
    /// <param name="item">当前媒体 DTO，Trickplay 可缺省或为 null。</param>
    /// <returns>已校验网格列表；损坏网格抛异常。</returns>
    private static IReadOnlyList<TrickplayInfo> ReadTrickplay(JsonElement item)
    {
        if (!item.TryGetProperty("Trickplay", out var data) || data.ValueKind == JsonValueKind.Null) return [];
        var result = new List<TrickplayInfo>();
        foreach (var source in data.EnumerateObject())
        foreach (var resolution in source.Value.EnumerateObject())
        {
            var value = resolution.Value;
            var info = new TrickplayInfo(source.Name, Integer(value, "Width") ?? 0, Integer(value, "Height") ?? 0,
                Integer(value, "TileWidth") ?? 0, Integer(value, "TileHeight") ?? 0, Integer(value, "Interval") ?? 0,
                Integer(value, "ThumbnailCount") ?? 0);
            info.Validate();
            result.Add(info);
        }
        return result;
    }

    /// <summary>只提取书籍格式，不保留服务端文件路径；容器字段优先于路径后缀。</summary>
    /// <param name="item">书籍详情或列表 DTO。</param>
    /// <returns>规范化扩展名；未知格式仍保留供阅读器明确拒绝。</returns>
    private static string ReadBookFormat(JsonElement item)
    {
        var container = Text(item, "Container").Trim();
        var format = container.Length > 0 ? container : System.IO.Path.GetExtension(Text(item, "Path"));
        return format.TrimStart('.').ToLowerInvariant();
    }

    /// <summary>解析一个明确归属当前条目的版本，仅保留可显示的技术字段。</summary>
    /// <param name="source">服务端媒体源 DTO。</param>
    /// <returns>版本身份及技术信息；缺少 ID 时拒绝响应。</returns>
    private static MediaVersion ReadVersion(JsonElement source) => new(Required(source, "Id"), Text(source, "Name"),
        Text(source, "Container"), Number(source, "Size"), Number(source, "Bitrate"), Number(source, "RunTimeTicks"),
        Elements(source, "MediaStreams").Select(ReadStream).ToArray());

    /// <summary>解析轨道编码、语言与源色彩信息，不把源 HDR 标记当成设备输出结果。</summary>
    /// <param name="stream">所属媒体版本内的轨道 DTO。</param>
    /// <returns>保留未知值的只读轨道信息。</returns>
    private static MediaStream ReadStream(JsonElement stream) => new()
    {
        Index = Integer(stream, "Index"), Type = Text(stream, "Type"), DisplayTitle = Text(stream, "DisplayTitle"),
        Codec = Text(stream, "Codec"), Profile = Text(stream, "Profile"), Language = Text(stream, "Language"),
        Width = Integer(stream, "Width"), Height = Integer(stream, "Height"), BitRate = Number(stream, "BitRate"),
        BitDepth = Integer(stream, "BitDepth"), Channels = Integer(stream, "Channels"), ChannelLayout = Text(stream, "ChannelLayout"),
        SampleRate = Integer(stream, "SampleRate"), FrameRate = Decimal(stream, "RealFrameRate") ?? Decimal(stream, "AverageFrameRate"),
        VideoRange = OptionalText(stream, "VideoRangeType") ?? Text(stream, "VideoRange"),
        ColorPrimaries = Text(stream, "ColorPrimaries"), ColorTransfer = Text(stream, "ColorTransfer"),
        DolbyVisionProfile = Integer(stream, "DvProfile"), IsDefault = Boolean(stream, "IsDefault"),
        IsForced = Boolean(stream, "IsForced"), IsExternal = Boolean(stream, "IsExternal")
    };

    /// <summary>读取可选数组；缺失或 null 为空，非数组直接失败。</summary>
    /// <param name="item">当前 JSON 对象。</param>
    /// <param name="property">本类固定属性名。</param>
    /// <returns>当前文档内的元素集合，仅允许在文档释放前消费。</returns>
    private static IEnumerable<JsonElement> Elements(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null ? value.EnumerateArray() : [];

    /// <summary>读取可选文本数组，空字符串不作为标签或分类展示。</summary>
    /// <param name="item">当前条目。</param>
    /// <param name="property">固定属性名。</param>
    /// <returns>独立文本集合，缺失为空。</returns>
    private static string[] Strings(JsonElement item, string property) =>
        Elements(item, property).Select(value => value.GetString() ?? "").Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();

    /// <summary>读取可选非空字符串；错误 JSON 类型继续抛出。</summary>
    /// <param name="item">当前条目或轨道。</param>
    /// <param name="property">固定属性名。</param>
    /// <returns>非空字符串或 null。</returns>
    private static string? OptionalText(JsonElement item, string property) => Text(item, property) is { Length: > 0 } value ? value : null;

    /// <summary>读取可选 32 位整数；溢出说明响应损坏，必须失败。</summary>
    /// <param name="item">当前条目或轨道。</param>
    /// <param name="property">固定属性名。</param>
    /// <returns>整数或未知 null。</returns>
    private static int? Integer(JsonElement item, string property) => Number(item, property) is { } value ? checked((int)value) : null;

    /// <summary>读取有限浮点数；NaN、Infinity 或错误类型不能进入 UI。</summary>
    /// <param name="item">当前条目或轨道。</param>
    /// <param name="property">固定属性名。</param>
    /// <returns>有限数字或未知 null。</returns>
    private static double? Decimal(JsonElement item, string property)
    {
        if (!item.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        var number = value.GetDouble();
        return double.IsFinite(number) ? number : throw new InvalidDataException("服务端数值无效。");
    }

    /// <summary>读取 ISO 日期，不依赖系统区域设置；服务端默认零日期视为未知，坏日期直接失败。</summary>
    /// <param name="item">当前媒体对象。</param>
    /// <param name="property">固定日期属性名。</param>
    /// <returns>有偏移的服务端日期；缺失或默认零日期返回 null。</returns>
    private static DateTimeOffset? Date(JsonElement item, string property)
    {
        // 只识别明确的默认值，不吞掉格式错误或排除真实历史日期。
        if (OptionalText(item, property) is not { } value) return null;
        var parsed = DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        return parsed == DateTimeOffset.MinValue ? null : parsed;
    }

    /// <summary>确保章节不产生负向定位。</summary>
    /// <param name="value">章节位置，100ns ticks。</param>
    /// <returns>原非负位置；负数拒绝。</returns>
    private static long NonNegative(long value) => value >= 0 ? value : throw new InvalidDataException("章节位置无效。");

    /// <summary>读取目录身份字典；保留大小写不同的来源键，同名重复属性取最后一个非空值。</summary>
    /// <param name="item">当前媒体条目。</param>
    /// <returns>按原始键精确区分的身份字典，缺失为空；错误值类型仍抛出解析异常。</returns>
    private static IReadOnlyDictionary<string, string> ReadProviderIds(JsonElement item)
    {
        var providers = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!item.TryGetProperty("ProviderIds", out var ids) || ids.ValueKind == JsonValueKind.Null) return providers;
        // JSON 属性名区分大小写；服务端插件可能并存 Tmdb/tmdb，不能在客户端合并并导致整页加载失败。
        foreach (var pair in ids.EnumerateObject())
            if (pair.Value.ValueKind != JsonValueKind.Null) providers[pair.Name] = pair.Value.GetString() ?? "";
        return providers;
    }
}
