using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Vela.Core;

namespace Vela.Network;

/// <summary>一页条目与服务器报告的总数。</summary>
/// <param name="Total">服务器未返回总数时等于本页条目数。</param>
public sealed record ItemPage(IReadOnlyList<MediaItem> Items, int Total);

public enum PlaybackReportEvent { Start, TimeUpdate, Pause, Unpause, Stopped }

/// <summary>
/// Jellyfin / Emby 共用的 API 客户端。不可变、无共享可变状态，可在任意线程并发使用。
/// 一个实例绑定「一台服务器的一条线路 + 一个已登录用户」；线路切换时由会话层重新创建实例。
/// 所有请求方法在失败时抛出 <see cref="ApiException"/>，取消时抛出 <see cref="OperationCanceledException"/>。
/// </summary>
/// <param name="serverId">所属 <see cref="SavedServer.Id"/>，写入返回的 <see cref="MediaItem.ServerId"/>。</param>
public sealed partial class MediaServerClient(
    string serverId, Uri baseUrl, MediaServerKind kind, string userId, string accessToken, ClientIdentity identity,
    HttpApiClient? http = null)
{
    private readonly HttpApiClient _http = http ?? new HttpApiClient();

    public string ServerId { get; } = serverId;
    public Uri BaseUrl { get; } = baseUrl;
    public MediaServerKind Kind { get; } = kind;
    public string UserId { get; } = userId;

    private IReadOnlyDictionary<string, string> Headers { get; } = new AuthorizationHeader(kind, identity, accessToken).Headers;

    /// <summary>列表接口统一请求的附加字段；少请求字段能明显减小响应体。</summary>
    internal const string ListFields =
        "Overview,Genres,ProviderIds,PrimaryImageAspectRatio,ParentBackdropItemId,ParentBackdropImageTags,CommunityRating,ProductionYear,MediaSourceCount";

    private static QueryItem Q(string name, string value) => new(name, value);
    private static QueryItem Q(string name, int value) => new(name, value.ToString(CultureInfo.InvariantCulture));

    private Task<T> GetAsync<T>(string path, IReadOnlyList<QueryItem> query, CancellationToken cancellationToken) =>
        _http.DecodeAsync<T>(new ApiRequest(path) { Query = query }, BaseUrl, Headers, cancellationToken);

    private Task SendAsync(HttpMethod method, string path, IReadOnlyList<QueryItem> query, CancellationToken cancellationToken) =>
        _http.DataAsync(new ApiRequest(path) { Method = method, Query = query }, BaseUrl, Headers, cancellationToken);

    private async Task<IReadOnlyList<MediaItem>> ItemsAsync(string path, IReadOnlyList<QueryItem> query, CancellationToken cancellationToken) =>
        Map((await GetAsync<QueryResult<BaseItemDto>>(path, query, cancellationToken).ConfigureAwait(false)).Items);

    private async Task<ItemPage> PageAsync(string path, IReadOnlyList<QueryItem> query, CancellationToken cancellationToken)
    {
        var result = await GetAsync<QueryResult<BaseItemDto>>(path, query, cancellationToken).ConfigureAwait(false);
        var items = Map(result.Items);
        return new ItemPage(items, result.TotalRecordCount ?? items.Count);
    }

    private IReadOnlyList<MediaItem> Map(IEnumerable<BaseItemDto> items) => [.. items.Select(item => item.ToMediaItem(ServerId))];

    // 浏览

    public Task<IReadOnlyList<MediaItem>> UserViewsAsync(CancellationToken cancellationToken = default) =>
        // ChildCount 用于「我的媒体」卡片下方的「N 项」。
        ItemsAsync($"/Users/{UserId}/Views", [Q("Fields", "ChildCount,PrimaryImageAspectRatio")], cancellationToken);

    /// <summary>继续观看，附带总数（首页显示「75 ›」）。</summary>
    /// <param name="parentId">只取某个媒体库内的条目（媒体库「推荐」分段）；null 为全部。</param>
    public Task<ItemPage> ResumeAsync(int limit = 20, int startIndex = 0, string? parentId = null, CancellationToken cancellationToken = default)
    {
        var query = new List<QueryItem>
        {
            Q("Limit", limit), Q("MediaTypes", "Video"), Q("Fields", ListFields),
            Q("EnableImageTypes", "Primary,Backdrop,Thumb"), Q("EnableTotalRecordCount", "true")
        };
        if (startIndex > 0) query.Add(Q("StartIndex", startIndex));
        if (parentId is not null) query.Add(Q("ParentId", parentId));
        return PageAsync($"/Users/{UserId}/Items/Resume", query, cancellationToken);
    }

    /// <summary>用户头像；用户未设置头像时服务器返回 404，界面显示占位。</summary>
    public Uri UserImageUrl => HttpApiClient.MakeUrl(BaseUrl, $"/Users/{UserId}/Images/Primary", [Q("maxWidth", 96), Q("quality", 90)]);

    /// <summary>接下来播放（各剧的下一集），附带总数。</summary>
    /// <param name="parentId">只取某个剧集库内的条目；null 为全部。</param>
    public Task<ItemPage> NextUpAsync(int limit = 20, int startIndex = 0, string? parentId = null, CancellationToken cancellationToken = default)
    {
        var query = new List<QueryItem>
        {
            Q("UserId", UserId), Q("Limit", limit), Q("Fields", ListFields), Q("EnableTotalRecordCount", "true")
        };
        if (startIndex > 0) query.Add(Q("StartIndex", startIndex));
        if (parentId is not null) query.Add(Q("ParentId", parentId));
        query.AddRange(NextUpCompatibilityQuery);
        return PageAsync("/Shows/NextUp", query, cancellationToken);
    }

    /// <summary>
    /// NextUp 的公共参数。Emby 新版的 NextUp 默认算法不返回看了一半的单集，「接下来」常为空；
    /// <c>LegacyNextUp=true</c> 恢复旧算法，Jellyfin 不认识该参数，不发送。显式要求图片与用户数据：
    /// 旧算法下缺省时可能不带单集图片 tag 与播放进度，卡片会显示占位图、没有剩余时长。
    /// </summary>
    private IEnumerable<QueryItem> NextUpCompatibilityQuery
    {
        get
        {
            yield return Q("EnableImages", "true");
            yield return Q("EnableUserData", "true");
            if (Kind == MediaServerKind.Emby) yield return Q("LegacyNextUp", "true");
        }
    }

    /// <summary>最新入库。注意该接口直接返回数组，不是 <c>QueryResult</c>。</summary>
    public async Task<IReadOnlyList<MediaItem>> LatestItemsAsync(string? parentId = null, int limit = 20, CancellationToken cancellationToken = default)
    {
        var query = new List<QueryItem> { Q("Limit", limit), Q("Fields", ListFields) };
        if (parentId is not null) query.Add(Q("ParentId", parentId));
        return Map(await GetAsync<List<BaseItemDto>>($"/Users/{UserId}/Items/Latest", query, cancellationToken).ConfigureAwait(false));
    }

    public Task<ItemPage> ItemsAsync(ItemQuery query, CancellationToken cancellationToken = default) =>
        PageAsync($"/Users/{UserId}/Items", [.. query.QueryItems, Q("Fields", ListFields)], cancellationToken);

    /// <summary>播放前取条目：VR 识别需要 Path / Tags / Video3DFormat，多段文件需要 PartCount。</summary>
    public async Task<MediaItem> ItemAsync(string id, CancellationToken cancellationToken = default)
    {
        var dto = await GetAsync<BaseItemDto>(
            $"/Users/{UserId}/Items/{id}",
            [Q("Fields", "Path,Tags,Video3DFormat,PartCount,Chapters,ProviderIds,Overview,MediaSources")],
            cancellationToken).ConfigureAwait(false);
        return dto.ToMediaItem(ServerId);
    }

    public async Task<IReadOnlyList<MediaItem>> SearchAsync(string term, int limit = 50, CancellationToken cancellationToken = default)
    {
        var page = await ItemsAsync(
            new ItemQuery { SearchTerm = term, IncludeItemTypes = ["Movie", "Series", "Episode"], Recursive = true, Limit = limit },
            cancellationToken).ConfigureAwait(false);
        return page.Items;
    }

    // 播放

    /// <summary>向服务器请求播放信息；服务器按 <paramref name="profile"/> 对应内核的能力决定直放、转封装或转码。</summary>
    /// <param name="subtitleStreamIndex">null 时发送 -1（不选字幕）。</param>
    /// <param name="bypassCache">为 true 时绕过短时缓存（如拖动预览流需要独立的转码 PlaySessionId）。</param>
    public Task<PlaybackInfoResponse> PlaybackInfoAsync(
        string itemId, PlaybackCapabilities capabilities, DeviceProfileKind profile, string? mediaSourceId = null, long startTicks = 0,
        int? audioStreamIndex = null, int? subtitleStreamIndex = null, CancellationToken cancellationToken = default, bool bypassCache = false)
    {
        var body = new PlaybackInfoBody
        {
            UserId = UserId,
            MaxStreamingBitrate = capabilities.MaxStreamingBitrate,
            StartTimeTicks = startTicks,
            MediaSourceId = mediaSourceId,
            AudioStreamIndex = audioStreamIndex,
            SubtitleStreamIndex = subtitleStreamIndex ?? -1,
            DeviceProfile = DeviceProfile.Make(profile, capabilities)
        };
        // STRM / 云挂载盘在 PlaybackInfo 期间可能同步触发服务端 ffprobe 或元数据刷新，耗时常超默认请求超时；
        // 提高最低超时并关闭线路故障上报，避免把服务端探测慢误判为线路不可达。
        var timeout = TimeSpan.FromSeconds(Math.Max(HttpApiClient.DefaultTimeout.TotalSeconds, 60));
        var request = ApiRequest.Post($"/Items/{itemId}/PlaybackInfo", body, [Q("UserId", UserId)]) with
        {
            Timeout = timeout,
            ReportsTransportFailure = false
        };
        if (bypassCache)
        {
            return _http.DecodeAsync<PlaybackInfoResponse>(request, BaseUrl, Headers, cancellationToken);
        }

        var exactKey = PlaybackInfoCache.CreateExactKey(
            BaseUrl, UserId, itemId, mediaSourceId, startTicks, audioStreamIndex, subtitleStreamIndex, capabilities, profile);
        var itemKey = new PlaybackInfoCache.ItemKey(BaseUrl.AbsoluteUri, UserId, itemId);
        var allowStrmReuse = capabilities.MaxStreamingBitrate >= 160_000_000
            && capabilities.MaxVideoWidth is null
            && capabilities.MaxVideoHeight is null
            && capabilities.AudioTranscodeMode == AudioTranscodeMode.Auto
            && audioStreamIndex is null
            && subtitleStreamIndex is null;

        return PlaybackInfoCache.ForScope(_http.CacheScope).ResolveAsync(
            exactKey,
            itemKey,
            mediaSourceId,
            allowStrmReuse,
            () => _http.DecodeAsync<PlaybackInfoResponse>(request, BaseUrl, Headers, CancellationToken.None),
            cancellationToken);
    }

    /// <summary>直放地址。播放内核不一定能为每个请求注入鉴权头，因此 token 走查询参数；返回值不得写入日志。</summary>
    /// <param name="container">容器扩展名；非 null 时路径为 <c>stream.{container}</c>。</param>
    public Uri DirectStreamUrl(string itemId, string mediaSourceId, string? playSessionId, string? container)
    {
        var query = new List<QueryItem>
        {
            Q("Static", "true"), Q("MediaSourceId", mediaSourceId), Q("DeviceId", identity.DeviceId),
            Q(Kind.TokenQueryName(), accessToken)
        };
        if (playSessionId is not null) query.Add(Q("PlaySessionId", playSessionId));
        return HttpApiClient.MakeUrl(BaseUrl, $"/Videos/{itemId}/{(container is null ? "stream" : $"stream.{container}")}", query);
    }

    /// <summary>把服务器返回的相对转码地址补全为绝对地址，并确保携带 token；返回值不得写入日志。</summary>
    public Uri AbsoluteUrl(string serverRelative)
    {
        var split = serverRelative.IndexOf('?');
        var path = split < 0 ? serverRelative : serverRelative[..split];
        var query = new List<QueryItem>();
        if (split >= 0)
        {
            foreach (var pair in serverRelative[(split + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = pair.IndexOf('=');
                query.Add(equals < 0
                    ? Q(Uri.UnescapeDataString(pair), "")
                    : Q(Uri.UnescapeDataString(pair[..equals]), Uri.UnescapeDataString(pair[(equals + 1)..])));
            }
        }
        var tokenName = Kind.TokenQueryName();
        if (!query.Any(item => item.Name.Equals(tokenName, StringComparison.OrdinalIgnoreCase) || item.Name == "api_key"))
        {
            query.Add(Q(tokenName, accessToken));
        }
        return HttpApiClient.MakeUrl(BaseUrl, path, query);
    }

    // 播放上报

    /// <summary>播放状态上报。服务器据此更新继续观看进度、已看标记与管理面板中的会话。</summary>
    public Task ReportPlaybackAsync(PlaybackReportEvent playbackEvent, PlaybackReportState state, CancellationToken cancellationToken = default)
    {
        var (path, eventName) = playbackEvent switch
        {
            PlaybackReportEvent.Start => ("/Sessions/Playing", null),
            PlaybackReportEvent.Stopped => ("/Sessions/Playing/Stopped", null),
            PlaybackReportEvent.TimeUpdate => ("/Sessions/Playing/Progress", "timeupdate"),
            PlaybackReportEvent.Pause => ("/Sessions/Playing/Progress", "pause"),
            PlaybackReportEvent.Unpause => ("/Sessions/Playing/Progress", "unpause"),
            _ => throw new ArgumentOutOfRangeException(nameof(playbackEvent))
        };
        var body = new PlaybackReportBody
        {
            ItemId = state.ItemId,
            MediaSourceId = state.MediaSourceId,
            PlaySessionId = state.PlaySessionId,
            PositionTicks = Ticks.FromSeconds(state.Position),
            IsPaused = state.IsPaused,
            PlayMethod = state.PlayMethod,
            AudioStreamIndex = state.AudioStreamIndex,
            SubtitleStreamIndex = state.SubtitleStreamIndex,
            EventName = eventName
        };
        return _http.DataAsync(ApiRequest.Post(path, body), BaseUrl, Headers, cancellationToken);
    }

    /// <summary>结束本设备在服务器上的转码进程。不调用时服务器会继续转码直到超时，白白占用 CPU / GPU。</summary>
    public Task StopActiveEncodingsAsync(string playSessionId, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, "/Videos/ActiveEncodings", [Q("DeviceId", identity.DeviceId), Q("PlaySessionId", playSessionId)], cancellationToken);

    // 片段 / 字幕 / 剧集

    /// <summary>Jellyfin 10.10+ 的片头 / 片尾片段。Emby 及旧版 Jellyfin 没有该接口（404），调用方应回退到章节标记。</summary>
    public async Task<IReadOnlyList<PlaybackSegment>> MediaSegmentsAsync(string itemId, CancellationToken cancellationToken = default)
    {
        var result = await GetAsync<QueryResult<MediaSegmentDto>>(
            $"/MediaSegments/{itemId}",
            [Q("includeSegmentTypes", "Intro"), Q("includeSegmentTypes", "Outro"), Q("includeSegmentTypes", "Recap"), Q("includeSegmentTypes", "Preview")],
            cancellationToken).ConfigureAwait(false);
        var segments = new List<PlaybackSegment>();
        foreach (var dto in result.Items)
        {
            PlaybackSegmentKind? segmentKind = dto.Type switch
            {
                "Intro" => PlaybackSegmentKind.Intro,
                "Outro" => PlaybackSegmentKind.Outro,
                "Recap" => PlaybackSegmentKind.Recap,
                "Preview" => PlaybackSegmentKind.Preview,
                _ => null
            };
            if (segmentKind is { } value) segments.Add(new PlaybackSegment(value, Ticks.Seconds(dto.StartTicks), Ticks.Seconds(dto.EndTicks)));
        }
        return segments;
    }

    /// <summary>字幕原始格式的地址（带 token），交给 mpv 直接加载；ASS 保留特效。返回值不得写入日志。</summary>
    /// <param name="codec">服务器给出的字幕编码（<c>ass</c> / <c>ssa</c> / <c>subrip</c> / <c>srt</c> / <c>webvtt</c> …）。</param>
    public Uri SubtitleStreamUrl(string itemId, string mediaSourceId, int streamIndex, string? codec)
    {
        var format = codec?.ToLowerInvariant() switch
        {
            "ass" => "ass",
            "ssa" => "ssa",
            "webvtt" or "vtt" => "vtt",
            _ => "srt"
        };
        return AbsoluteUrl($"/Videos/{itemId}/{mediaSourceId}/Subtitles/{streamIndex}/Stream.{format}");
    }

    /// <summary>
    /// 文本字幕原文。SRT / WebVTT 直接取原始格式，其余文本格式（ASS 等）请服务器转换为 WebVTT；两者都由 WebVTT 解析器解析。
    /// 路径为 <c>/Subtitles/{index}/0/Stream.{格式}</c>（<c>0</c> 为起始 tick）。
    /// 内嵌字幕要服务器读完整个视频文件才能提取：文件在网盘挂载盘上时可能长达数分钟，超时放宽到 120 秒；
    /// mpv 内核直接从视频流读取内嵌字幕，不走这里。
    /// </summary>
    /// <exception cref="ApiException">响应不是可识别的文本编码。</exception>
    public async Task<string> SubtitleTextAsync(string itemId, string mediaSourceId, int streamIndex, string? codec, CancellationToken cancellationToken = default)
    {
        var format = codec?.ToLowerInvariant() is "subrip" or "srt" ? "srt" : "vtt";
        var response = await _http.DataAsync(
            new ApiRequest($"/Videos/{itemId}/{mediaSourceId}/Subtitles/{streamIndex}/0/Stream.{format}") { Timeout = TimeSpan.FromSeconds(120) },
            BaseUrl, Headers, cancellationToken).ConfigureAwait(false);
        return DecodeSubtitleText(response.Data) ?? throw ApiException.Decoding("字幕不是文本");
    }

    /// <summary>
    /// 字幕文本解码：服务器转换时通常输出 UTF-8，但部分服务器会原样透传字幕文件的编码。
    /// 中文 SRT 常见 GBK / GB18030 或 Big5，按 Latin-1 解码会变成乱码，因此依次尝试，最后才退回 Latin-1。
    /// </summary>
    public static string? DecodeSubtitleText(byte[] data)
    {
        if (data.Length >= 2 && ((data[0] == 0xFF && data[1] == 0xFE) || (data[0] == 0xFE && data[1] == 0xFF)))
        {
            // 带 BOM 的 UTF-16：按 BOM 决定字节序并跳过 BOM。
            return (data[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(data, 2, data.Length - 2);
        }
        // GB18030 / Big5 不在 .NET 默认编码集中，需注册代码页提供程序（重复注册无副作用）。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding[] candidates =
        [
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            Encoding.GetEncoding("gb18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            Encoding.GetEncoding("big5", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
        ];
        foreach (var candidate in candidates)
        {
            try
            {
                var text = candidate.GetString(data);
                return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
            }
            catch (DecoderFallbackException)
            {
                // 不是这种编码，尝试下一种。
            }
        }
        return Encoding.Latin1.GetString(data);
    }

    /// <summary>某一季的单集（按播出顺序）；<paramref name="seasonId"/> 为 null 时返回全剧。只请求必要字段以减小长篇番剧的响应体。</summary>
    public Task<IReadOnlyList<MediaItem>> EpisodesAsync(string seriesId, string? seasonId = null, CancellationToken cancellationToken = default)
    {
        var query = new List<QueryItem> { Q("UserId", UserId), Q("Fields", "Overview,ParentBackdropItemId,ParentBackdropImageTags") };
        if (seasonId is not null) query.Add(Q("SeasonId", seasonId));
        return ItemsAsync($"/Shows/{seriesId}/Episodes", query, cancellationToken);
    }

    // 图片

    /// <summary>图片地址带 tag，内容变化时 URL 随之变化，因此可以长期缓存。没有对应 tag 时返回 null，避免请求必然 404 的地址。</summary>
    /// <param name="enableImageEnhancers">Emby 服务器是否启用海报增强器（仅对主海报生效，关闭时附带禁用参数）。</param>
    public Uri? ImageUrl(MediaItem item, MediaImageKind imageKind, int maxWidth, bool enableImageEnhancers = true)
    {
        if (imageKind != MediaImageKind.Backdrop)
        {
            return item.ImageTags.TryGetValue(imageKind, out var tag)
                ? ImageUrl(item.Id, imageKind.ApiName(), tag, maxWidth, disableEnhancers: Kind == MediaServerKind.Emby && !enableImageEnhancers && imageKind == MediaImageKind.Primary)
                : null;
        }
        if (item.BackdropImageTags.Count > 0) return ImageUrl(item.Id, "Backdrop", item.BackdropImageTags[0], maxWidth);
        // 剧集没有自己的背景图时回退到父级（剧）的图片。
        return item.ParentBackdropItemId is { } parent && item.ParentBackdropImageTags.Count > 0
            ? ImageUrl(parent, "Backdrop", item.ParentBackdropImageTags[0], maxWidth)
            : null;
    }

    private Uri ImageUrl(string itemId, string path, string tag, int maxWidth, bool disableEnhancers = false)
    {
        var query = new List<QueryItem> { Q("tag", tag), Q("maxWidth", maxWidth), Q("quality", 90) };
        if (disableEnhancers)
        {
            query.Add(Q("HasImageEnhancers", "false"));
            query.Add(Q("EnableImageEnhancers", "false"));
        }
        return HttpApiClient.MakeUrl(BaseUrl, $"/Items/{itemId}/Images/{path}", query);
    }
}

/// <summary>
/// 短时复用刚完成的 PlaybackInfo（如详情页静默探测后紧接着点播）并合并同条目并发请求，
/// 避免对 Jellyfin STRM 连续重复触发服务端 ffprobe 与元数据刷新。
/// 按 <see cref="HttpApiClient.CacheScope"/> 隔离，保证生产跨页命中且单元测试互不干扰。
/// </summary>
internal sealed class PlaybackInfoCache
{
    private const long TtlMs = 45_000L;
    private const int MaxEntries = 32;

    private static readonly ConditionalWeakTable<object, PlaybackInfoCache> Scopes = new();

    internal static PlaybackInfoCache ForScope(object scope) => Scopes.GetOrCreateValue(scope);

    internal readonly record struct ExactKey(
        string BaseUrl,
        string UserId,
        string ItemId,
        string? MediaSourceId,
        long StartTicks,
        int? AudioStreamIndex,
        int? SubtitleStreamIndex,
        bool SupportsAV1,
        bool SupportsHEVC,
        bool SupportsDolbyVision,
        bool SupportsHDR10,
        int MaxAudioChannels,
        bool SupportsEAC3,
        int MaxStreamingBitrate,
        int? MaxVideoWidth,
        int? MaxVideoHeight,
        AudioTranscodeMode AudioTranscodeMode,
        CpuDecodeTier CpuTier,
        string VideoCodecsKey,
        DeviceProfileKind Profile);

    internal readonly record struct ItemKey(string BaseUrl, string UserId, string ItemId);

    internal readonly record struct DirectPlayKey(string BaseUrl, string UserId, string ItemId, DeviceProfileKind Profile);

    private sealed record CacheEntry(PlaybackInfoResponse Response, long CachedAtMs);

    private readonly ConcurrentDictionary<ExactKey, CacheEntry> _exactCache = new();
    private readonly ConcurrentDictionary<ItemKey, CacheEntry> _strmCache = new();
    private readonly ConcurrentDictionary<DirectPlayKey, CacheEntry> _directPlayCache = new();
    private readonly ConcurrentDictionary<ExactKey, Task<PlaybackInfoResponse>> _inFlightExact = new();
    private readonly ConcurrentDictionary<ItemKey, Task<PlaybackInfoResponse>> _inFlightItem = new();
    private readonly ConcurrentDictionary<DirectPlayKey, Task<PlaybackInfoResponse>> _inFlightDirectPlay = new();

    internal static ExactKey CreateExactKey(
        Uri baseUrl,
        string userId,
        string itemId,
        string? mediaSourceId,
        long startTicks,
        int? audioStreamIndex,
        int? subtitleStreamIndex,
        PlaybackCapabilities capabilities,
        DeviceProfileKind profile)
    {
        var codecsKey = capabilities.VideoCodecs is { Count: > 0 } codecs
            ? string.Join('|', codecs.Select(c => $"{c.Codec}:{(c.HardwareAccelerated ? 1 : 0)}:{c.MaxWidth}:{(c.Supports10Bit ? 1 : 0)}"))
            : "";
        return new ExactKey(
            baseUrl.AbsoluteUri,
            userId,
            itemId,
            mediaSourceId,
            startTicks,
            audioStreamIndex,
            subtitleStreamIndex,
            capabilities.SupportsAV1,
            capabilities.SupportsHEVC,
            capabilities.SupportsDolbyVision,
            capabilities.SupportsHDR10,
            capabilities.MaxAudioChannels,
            capabilities.SupportsEAC3,
            capabilities.MaxStreamingBitrate,
            capabilities.MaxVideoWidth,
            capabilities.MaxVideoHeight,
            capabilities.AudioTranscodeMode,
            capabilities.CpuTier,
            codecsKey,
            profile);
    }

    private static bool IsDirectHttpStrm(MediaSourceInfo source)
    {
        if (!string.Equals(source.Protocol, "Http", StringComparison.OrdinalIgnoreCase)) return false;
        var path = source.Path?.Trim();
        return path is not null
            && (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsReusableDirectPlay(MediaSourceInfo source) =>
        source.SupportsDirectPlay && !source.IsDiscImage && source.MediaStreams.Count > 0;

    private static bool MatchesStrmReuse(PlaybackInfoResponse response, string? mediaSourceId)
    {
        if (response.MediaSources.Count == 0) return false;
        if (mediaSourceId is not null)
        {
            var matched = response.MediaSources.FirstOrDefault(s => string.Equals(s.Id, mediaSourceId, StringComparison.OrdinalIgnoreCase));
            return matched is not null && IsDirectHttpStrm(matched);
        }
        return response.MediaSources.All(IsDirectHttpStrm);
    }

    private static bool MatchesDirectPlayReuse(PlaybackInfoResponse response, string? mediaSourceId)
    {
        if (response.MediaSources.Count == 0) return false;
        if (mediaSourceId is not null)
        {
            var matched = response.MediaSources.FirstOrDefault(s => string.Equals(s.Id, mediaSourceId, StringComparison.OrdinalIgnoreCase));
            return matched is not null && IsReusableDirectPlay(matched);
        }
        return response.MediaSources.All(IsReusableDirectPlay);
    }

    private static void PruneIfNeeded<TKey>(ConcurrentDictionary<TKey, CacheEntry> cache, long nowMs) where TKey : notnull
    {
        if (cache.Count < MaxEntries) return;
        foreach (var pair in cache)
        {
            if (nowMs - pair.Value.CachedAtMs > TtlMs) cache.TryRemove(pair.Key, out _);
        }
        if (cache.Count < MaxEntries) return;
        var oldest = cache.OrderBy(pair => pair.Value.CachedAtMs).FirstOrDefault();
        if (oldest.Value is not null) cache.TryRemove(oldest.Key, out _);
    }

    internal async Task<PlaybackInfoResponse> ResolveAsync(
        ExactKey exactKey,
        ItemKey itemKey,
        string? mediaSourceId,
        bool allowStrmReuse,
        Func<Task<PlaybackInfoResponse>> fetch,
        CancellationToken cancellationToken)
    {
        var directKey = new DirectPlayKey(exactKey.BaseUrl, exactKey.UserId, exactKey.ItemId, exactKey.Profile);
        var nowMs = Environment.TickCount64;
        if (_exactCache.TryGetValue(exactKey, out var exactEntry))
        {
            if (nowMs - exactEntry.CachedAtMs <= TtlMs) return exactEntry.Response;
            _exactCache.TryRemove(exactKey, out _);
        }
        if (allowStrmReuse && _strmCache.TryGetValue(itemKey, out var strmEntry))
        {
            if (nowMs - strmEntry.CachedAtMs <= TtlMs)
            {
                if (MatchesStrmReuse(strmEntry.Response, mediaSourceId)) return strmEntry.Response;
            }
            else
            {
                _strmCache.TryRemove(itemKey, out _);
            }
        }
        if (allowStrmReuse && _directPlayCache.TryGetValue(directKey, out var directEntry))
        {
            if (nowMs - directEntry.CachedAtMs <= TtlMs)
            {
                if (MatchesDirectPlayReuse(directEntry.Response, mediaSourceId)) return directEntry.Response;
            }
            else
            {
                _directPlayCache.TryRemove(directKey, out _);
            }
        }
        if (_inFlightExact.TryGetValue(exactKey, out var existingTask))
        {
            return await existingTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        if (allowStrmReuse && _inFlightDirectPlay.TryGetValue(directKey, out var directTask))
        {
            try
            {
                var probed = await directTask.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (MatchesDirectPlayReuse(probed, mediaSourceId)) return probed;
            }
            catch when (!cancellationToken.IsCancellationRequested)
            {
            }
        }
        if (allowStrmReuse && _inFlightItem.TryGetValue(itemKey, out var itemTask))
        {
            try
            {
                var probed = await itemTask.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (MatchesStrmReuse(probed, mediaSourceId)) return probed;
            }
            catch when (!cancellationToken.IsCancellationRequested)
            {
                // 前序后台探测失败时继续按当前请求参数发起独立请求。
            }
        }

        var tcs = new TaskCompletionSource<PlaybackInfoResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sharedTask = _inFlightExact.GetOrAdd(exactKey, tcs.Task);
        if (!ReferenceEquals(sharedTask, tcs.Task))
        {
            return await sharedTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        var registeredItemTask = _inFlightItem.TryAdd(itemKey, tcs.Task);
        var registeredDirectTask = _inFlightDirectPlay.TryAdd(directKey, tcs.Task);
        _ = RunFetchAsync(exactKey, itemKey, directKey, registeredItemTask, registeredDirectTask, fetch, tcs);
        return await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RunFetchAsync(
        ExactKey exactKey,
        ItemKey itemKey,
        DirectPlayKey directKey,
        bool registeredItemTask,
        bool registeredDirectTask,
        Func<Task<PlaybackInfoResponse>> fetch,
        TaskCompletionSource<PlaybackInfoResponse> tcs)
    {
        try
        {
            var response = await fetch().ConfigureAwait(false);
            var storedAt = Environment.TickCount64;
            PruneIfNeeded(_exactCache, storedAt);
            _exactCache[exactKey] = new CacheEntry(response, storedAt);
            if (response.MediaSources.Count > 0 && response.MediaSources.All(IsDirectHttpStrm))
            {
                PruneIfNeeded(_strmCache, storedAt);
                _strmCache[itemKey] = new CacheEntry(response, storedAt);
            }
            if (response.MediaSources.Count > 0 && response.MediaSources.All(IsReusableDirectPlay))
            {
                PruneIfNeeded(_directPlayCache, storedAt);
                _directPlayCache[directKey] = new CacheEntry(response, storedAt);
            }
            tcs.TrySetResult(response);
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
        finally
        {
            _inFlightExact.TryRemove(new KeyValuePair<ExactKey, Task<PlaybackInfoResponse>>(exactKey, tcs.Task));
            if (registeredItemTask)
            {
                _inFlightItem.TryRemove(new KeyValuePair<ItemKey, Task<PlaybackInfoResponse>>(itemKey, tcs.Task));
            }
            if (registeredDirectTask)
            {
                _inFlightDirectPlay.TryRemove(new KeyValuePair<DirectPlayKey, Task<PlaybackInfoResponse>>(directKey, tcs.Task));
            }
        }
    }
}
