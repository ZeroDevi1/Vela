namespace Vela.Domain;

/// <summary>服务器返回的人员身份；角色名称不能替代人员 ID。</summary>
/// <param name="Id">当前服务器人员条目 ID；缺失时不能打开人物页。</param>
/// <param name="Name">演员或制作人员显示名。</param>
/// <param name="Role">饰演角色或职务，缺失为空。</param>
/// <param name="Type">Actor、Director、Writer 等服务端类型。</param>
/// <param name="PrimaryImageTag">人物头像版本，缺失为 null。</param>
public sealed record MediaPerson(string? Id, string Name, string Role, string Type, string? PrimaryImageTag);

/// <summary>一个媒体版本内的真实轨道信息；Index 仅在所属版本内有效。</summary>
public sealed record MediaStream
{
    /// <summary>服务端轨道索引；未提供为 null，不能用列表位置代替。</summary>
    public int? Index { get; init; }
    /// <summary>Video、Audio、Subtitle 等类型。</summary>
    public string Type { get; init; } = "";
    /// <summary>服务端显示标题，缺失时由 UI 组合已知字段。</summary>
    public string DisplayTitle { get; init; } = "";
    /// <summary>编码名称，例如 hevc、aac、ass。</summary>
    public string Codec { get; init; } = "";
    /// <summary>编码 profile，未提供为空。</summary>
    public string Profile { get; init; } = "";
    /// <summary>语言代码，未知为空。</summary>
    public string Language { get; init; } = "";
    /// <summary>视频宽度，单位像素；非视频或未知为 null。</summary>
    public int? Width { get; init; }
    /// <summary>视频高度，单位像素；非视频或未知为 null。</summary>
    public int? Height { get; init; }
    /// <summary>服务端报告的码率，单位 bit/s；未知为 null。</summary>
    public long? BitRate { get; init; }
    /// <summary>色彩或音频采样位深，单位 bit；未知为 null。</summary>
    public int? BitDepth { get; init; }
    /// <summary>音频声道数，未知为 null。</summary>
    public int? Channels { get; init; }
    /// <summary>音频声道布局名称，未知为空。</summary>
    public string ChannelLayout { get; init; } = "";
    /// <summary>音频采样率，单位 Hz；未知为 null。</summary>
    public int? SampleRate { get; init; }
    /// <summary>视频帧率，单位帧/秒；未知为 null。</summary>
    public double? FrameRate { get; init; }
    /// <summary>服务器报告的 SDR/HDR10/DOVI 等源范围，不代表显示器实际输出。</summary>
    public string VideoRange { get; init; } = "";
    /// <summary>色彩基色，例如 bt2020；未知为空。</summary>
    public string ColorPrimaries { get; init; } = "";
    /// <summary>传递函数，例如 smpte2084；未知为空。</summary>
    public string ColorTransfer { get; init; } = "";
    /// <summary>Dolby Vision 源 profile，未知为 null，不据此推测输出能力。</summary>
    public int? DolbyVisionProfile { get; init; }
    /// <summary>默认轨道标记，未知为 null。</summary>
    public bool? IsDefault { get; init; }
    /// <summary>强制字幕标记，未知为 null。</summary>
    public bool? IsForced { get; init; }
    /// <summary>是否为外部字幕或轨道，未知为 null。</summary>
    public bool? IsExternal { get; init; }
}

/// <summary>服务端媒体版本的技术信息；不包含文件路径和认证地址。</summary>
/// <param name="Id">所属条目的版本 ID，不能跨条目选择。</param>
/// <param name="Name">版本显示名。</param>
/// <param name="Container">容器名称。</param>
/// <param name="Size">文件大小，单位 byte；未知为 null。</param>
/// <param name="BitRate">总码率，单位 bit/s；未知为 null。</param>
/// <param name="RunTimeTicks">时长，100ns ticks；未知为 null。</param>
/// <param name="Streams">这个版本的轨道列表，缺失为空。</param>
public sealed record MediaVersion(string Id, string Name, string Container, long? Size, long? BitRate,
    long? RunTimeTicks, IReadOnlyList<MediaStream> Streams);

/// <summary>服务端章节与缩略图；位置始终采用 100ns ticks。</summary>
/// <param name="Name">章节显示名称，允许为空。</param>
/// <param name="StartTicks">非负章节起点。</param>
/// <param name="ImageTag">章节缩略图版本标签，缺失为 null。</param>
/// <param name="MarkerType">服务端标记类型，未提供为空；播放策略只识别明确定义的标准标记名。</param>
public sealed record MediaChapter(string Name, long StartTicks, string? ImageTag, string MarkerType);

/// <summary>详情与列表共享的可选元数据；未返回的值保持未知，不以默认数值冒充真实信息。</summary>
public sealed record MediaMetadata
{
    /// <summary>按媒体版本与分辨率区分的预览网格；未生成预览时为空。</summary>
    public IReadOnlyList<TrickplayInfo> Trickplay { get; init; } = [];
    /// <summary>书籍格式扩展名，不含点和路径；非书籍或服务端未提供时为空。</summary>
    public string BookFormat { get; init; } = "";
    /// <summary>原始标题，缺失为空。</summary>
    public string OriginalTitle { get; init; } = "";
    /// <summary>服务端宣传语，可为空集合。</summary>
    public IReadOnlyList<string> Taglines { get; init; } = [];
    /// <summary>流派名称，用于显示及服务器范围筛选。</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];
    /// <summary>服务端标签，不是本地生成分类。</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
    /// <summary>制片公司或发行单位名称。</summary>
    public IReadOnlyList<string> Studios { get; init; } = [];
    /// <summary>演员、导演、编剧等人员，按服务器顺序显示。</summary>
    public IReadOnlyList<MediaPerson> People { get; init; } = [];
    /// <summary>该条目的全部已返回版本；不能扩展为同名条目的版本。</summary>
    public IReadOnlyList<MediaVersion> Versions { get; init; } = [];
    /// <summary>条目级轨道列表，服务端未返回版本时仍可显示技术信息。</summary>
    public IReadOnlyList<MediaStream> Streams { get; init; } = [];
    /// <summary>章节列表，按服务端顺序保留。</summary>
    public IReadOnlyList<MediaChapter> Chapters { get; init; } = [];
    /// <summary>TMDB/IMDb 等目录身份；用于精确关联，不能以标题相似替代。</summary>
    public IReadOnlyDictionary<string, string> ProviderIds { get; init; } = new Dictionary<string, string>();
    /// <summary>发行或首播日期，服务端缺失为 null。</summary>
    public DateTimeOffset? PremiereDate { get; init; }
    /// <summary>入库时间，服务端缺失为 null。</summary>
    public DateTimeOffset? DateCreated { get; init; }
    /// <summary>公众评分，服务端原值，未知为 null。</summary>
    public double? CommunityRating { get; init; }
    /// <summary>影评人评分，服务端原值，未知为 null。</summary>
    public double? CriticRating { get; init; }
    /// <summary>家长分级文本，未知为空。</summary>
    public string OfficialRating { get; init; } = "";
    /// <summary>集、季或曲目编号；特别篇允许 0，未知为 null。</summary>
    public int? IndexNumber { get; init; }
    /// <summary>多集文件覆盖的末集编号；缺失表示单集，异常范围由消费方明确处理。</summary>
    public int? IndexNumberEnd { get; init; }
    /// <summary>父季或唱片编号，未知为 null。</summary>
    public int? ParentIndexNumber { get; init; }
    /// <summary>所属系列 ID，缺失为 null。</summary>
    public string? SeriesId { get; init; }
    /// <summary>所属系列主海报的版本标签；与 SeriesId 配对，缺失时不构造图片请求。</summary>
    public string? SeriesPrimaryImageTag { get; init; }
    /// <summary>所属系列显示名，缺失为空。</summary>
    public string SeriesName { get; init; } = "";
    /// <summary>所属季 ID，缺失为 null。</summary>
    public string? SeasonId { get; init; }
    /// <summary>所属季显示名，缺失为空。</summary>
    public string SeasonName { get; init; } = "";
    /// <summary>媒体库分类，如 movies、tvshows、music、books，未提供为空。</summary>
    public string CollectionType { get; init; } = "";
    /// <summary>直接子项数量，未知为 null。</summary>
    public int? ChildCount { get; init; }
    /// <summary>服务端系列状态，如 Continuing、Ended。</summary>
    public string Status { get; init; } = "";
    /// <summary>专辑名称，未提供为空。</summary>
    public string Album { get; init; } = "";
    /// <summary>所属专辑 ID，缺失为 null。</summary>
    public string? AlbumId { get; init; }
    /// <summary>歌曲或专辑的艺术家名称，按服务器顺序。</summary>
    public IReadOnlyList<string> Artists { get; init; } = [];
}
