using Vela.Core;
using Vela.Network;

namespace Vela.Data;

public enum StreamMethod
{
    /// <summary>原文件直放（含 STRM 原始地址）。</summary>
    DirectPlay,
    /// <summary>服务器转封装或转码后的 HLS。</summary>
    Transcode
}

/// <summary>解析后的可播放流。<see cref="Url"/> 可能带访问 token，不得写入日志。</summary>
public sealed record ResolvedStream
{
    public required Uri Url { get; init; }
    public required StreamMethod Method { get; init; }
    public required MediaSourceInfo MediaSource { get; init; }
    public string? PlaySessionId { get; init; }
    /// <summary>请求时指定的音轨；null 表示服务器默认。</summary>
    public int? AudioStreamIndex { get; init; }
    /// <summary>烧录进画面的图形字幕；null 表示未烧录（文本字幕由客户端渲染，不经过这里）。</summary>
    public int? BurnedSubtitleIndex { get; init; }
    /// <summary>STRM / 外部直链所需的 HTTP 请求头（含统一 User-Agent）。</summary>
    public IReadOnlyDictionary<string, string> HttpHeaders { get; init; } = new Dictionary<string, string>();
    /// <summary>单文件 ISO 镜像的直连候选：会话层先尝试用 <see cref="IsoHttpProxy"/> 拆包主片，失败时回退到 <see cref="IsoFallbackTranscodingUrl"/>。</summary>
    public bool IsIsoDirectCandidate { get; init; }
    /// <summary><see cref="IsIsoDirectCandidate"/> 拆包失败时的服务器转码回退地址；服务器未给出时为 null。</summary>
    public Uri? IsoFallbackTranscodingUrl { get; init; }

    /// <summary>上报给服务器的 PlayMethod。</summary>
    public string ReportPlayMethod => Method == StreamMethod.DirectPlay ? "DirectPlay" : "Transcode";

    private bool IsHlsTranscode => Method == StreamMethod.Transcode && Url.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);

    private IEnumerable<(string Name, string Value)> QueryItems =>
        Url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Select(parts => (Uri.UnescapeDataString(parts[0]), parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : ""));

    /// <summary>
    /// 服务器转封装的 HLS 主播放列表加上所有文本字幕轨（<c>EnableSubtitlesInManifest</c>）。系统画中画只渲染播放器自己的字幕轨，
    /// 带上字幕组后进入画中画时选中对应轨即可显示字幕。直放或非 HLS 地址原样返回。
    /// </summary>
    public Uri UrlWithSubtitlesInManifest
    {
        get
        {
            if (!IsHlsTranscode || QueryItems.Any(item => item.Name.Equals("EnableSubtitlesInManifest", StringComparison.OrdinalIgnoreCase))) return Url;
            var separator = Url.Query.Length > 0 ? "&" : "?";
            return new Uri(Url.AbsoluteUri + separator + "EnableSubtitlesInManifest=true");
        }
    }

    /// <summary>
    /// 字幕在 <see cref="UrlWithSubtitlesInManifest"/> 的字幕组中的序号：服务器按媒体源中文本字幕流的顺序（含外挂文本字幕）写入。
    /// 图形字幕、非转码或已烧录字幕（服务器此时不写字幕组）时为 null。
    /// </summary>
    public int? ManifestSubtitleOrdinal(int streamIndex)
    {
        if (Method != StreamMethod.Transcode || BurnedSubtitleIndex is not null) return null;
        var ordinal = MediaSource.SubtitleStreams.Where(stream => stream.IsTextSubtitle).ToList().FindIndex(stream => stream.Index == streamIndex);
        return ordinal < 0 ? null : ordinal;
    }

    /// <summary>服务器在转码地址的 <c>TranscodeReasons</c> 参数中给出的原因（例如 <c>ContainerNotSupported</c>）；直放时为空。</summary>
    public IReadOnlyList<string> TranscodeReasons =>
        Method != StreamMethod.Transcode
            ? []
            : [.. QueryItems.Where(item => item.Name.Equals("TranscodeReasons", StringComparison.OrdinalIgnoreCase))
                .Take(1).SelectMany(item => item.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))];
}

public enum PlaybackResolveErrorKind
{
    NoMediaSource,
    Unsupported,
    /// <summary>蓝光 / DVD 原盘只能由服务器读取后转封装，服务器没有给出转码地址（通常是用户没有转码权限）。</summary>
    DiscNeedsServer
}

/// <summary>选流失败。<see cref="Exception.Message"/> 可直接展示。</summary>
public sealed class PlaybackResolveException(PlaybackResolveErrorKind kind) : Exception(kind switch
{
    PlaybackResolveErrorKind.NoMediaSource => "服务器没有返回可用的媒体源",
    PlaybackResolveErrorKind.Unsupported => "当前播放内核无法播放该媒体源，且服务器未提供转码",
    _ => "蓝光 / DVD 原盘需要服务器转封装播放，请在服务器上为该用户开启转码"
})
{
    public PlaybackResolveErrorKind Kind { get; } = kind;
}

/// <summary>下载用的流。</summary>
/// <param name="IsHls">true：服务器转码的 HLS（分片下载）；false：原文件。</param>
/// <param name="FileExtension">原文件的扩展名（容器），用于保存文件名；HLS 为 <c>m3u8</c>。</param>
public sealed record DownloadSource(Uri Url, bool IsHls, string FileExtension, string? PlaySessionId);

/// <summary>
/// 根据 PlaybackInfo 选择播放方式：能直放就直放（画质与 HDR 元数据完整保留），否则使用服务器给出的转码地址。
/// 蓝光 / DVD 原盘始终用服务器的转封装 / 转码地址：播放器读不了原盘结构。无状态，可并发使用。
/// </summary>
public static class PlaybackResolver
{
    /// <summary>预览流码率上限（bit/s）：约 480p，足够 480 像素宽的缩略图。</summary>
    internal const int PreviewBitrate = 1_200_000;

    private static string? FirstContainer(MediaSourceInfo source) => source.Container?.Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

    /// <param name="mediaSourceId">指定版本；null 时按 <paramref name="versionPreference"/> 挑选。</param>
    /// <param name="startTime">起播位置（秒），转码时服务器从这里开始。</param>
    /// <param name="burnSubtitleIndex">要烧录进画面的图形字幕；非 null 时服务器不会给出直放。</param>
    /// <param name="allowIsoDirect">是否允许返回单文件 ISO 的直连候选（改按系统内核或强制转码重选流时传 false）。</param>
    /// <exception cref="ApiException">PlaybackInfo 请求失败。</exception>
    /// <exception cref="PlaybackResolveException">没有媒体源、原盘没有转码地址，或既不能直放也没有转码地址。</exception>
    public static async Task<ResolvedStream> ResolveAsync(
        MediaItem item, SavedServer server, MediaServerClient client, PlaybackCapabilities capabilities, DeviceProfileKind profile,
        string? mediaSourceId = null, MediaVersionPreference versionPreference = MediaVersionPreference.ServerDefault, double startTime = 0,
        int? audioStreamIndex = null, int? burnSubtitleIndex = null, CancellationToken cancellationToken = default, bool allowIsoDirect = true)
    {
        var info = await client.PlaybackInfoAsync(
            item.Id, capabilities, profile, mediaSourceId, Ticks.FromSeconds(startTime), audioStreamIndex, burnSubtitleIndex, cancellationToken).ConfigureAwait(false);
        var source = info.MediaSources.FirstOrDefault(candidate => candidate.Id == mediaSourceId)
            ?? MediaSelection.PreferredSource(info.MediaSources, versionPreference)
            ?? throw new PlaybackResolveException(PlaybackResolveErrorKind.NoMediaSource);
        ResolvedStream Stream(Uri url, StreamMethod method) => new()
        {
            Url = url, Method = method, MediaSource = source, PlaySessionId = info.PlaySessionId, AudioStreamIndex = audioStreamIndex,
            BurnedSubtitleIndex = method == StreamMethod.Transcode ? burnSubtitleIndex : null
        };

        if (source.IsDiscImage)
        {
            var fallbackTranscode = source.TranscodingUrl is { } relative ? client.AbsoluteUrl(relative) : null;
            if (allowIsoDirect && source.IsIsoImage && burnSubtitleIndex is null)
            {
                if (server.PreferStrmOriginalPath && source.Protocol == "Http"
                    && Uri.TryCreate(source.Path, UriKind.Absolute, out var originalStrm) && originalStrm.Scheme is "http" or "https")
                {
                    return Stream(originalStrm, StreamMethod.DirectPlay) with
                    {
                        HttpHeaders = source.StrmPlaybackHeaders,
                        IsIsoDirectCandidate = true,
                        IsoFallbackTranscodingUrl = fallbackTranscode
                    };
                }
                if (fallbackTranscode is null || source.SupportsDirectPlay)
                {
                    return Stream(client.DirectStreamUrl(item.Id, source.Id, info.PlaySessionId, "iso"), StreamMethod.DirectPlay) with
                    {
                        HttpHeaders = source.DirectPlayHeaders,
                        IsIsoDirectCandidate = true,
                        IsoFallbackTranscodingUrl = fallbackTranscode
                    };
                }
            }
            return fallbackTranscode is not null
                ? Stream(fallbackTranscode, StreamMethod.Transcode)
                : throw new PlaybackResolveException(PlaybackResolveErrorKind.DiscNeedsServer);
        }
        // STRM：Path 是 http(s) 时按用户偏好直接播放原始地址，不经服务器中转，同时透传 STRM 所需请求头（含固定 User-Agent）。
        if (server.PreferStrmOriginalPath && source.Protocol == "Http"
            && Uri.TryCreate(source.Path, UriKind.Absolute, out var original) && original.Scheme is "http" or "https")
        {
            return Stream(original, StreamMethod.DirectPlay) with { HttpHeaders = source.StrmPlaybackHeaders };
        }
        // 需要烧录字幕时服务器不会给出直放；其余情况能直放就直放。
        if (source.SupportsDirectPlay && burnSubtitleIndex is null)
        {
            return Stream(client.DirectStreamUrl(item.Id, source.Id, info.PlaySessionId, FirstContainer(source)), StreamMethod.DirectPlay) with
            {
                HttpHeaders = source.DirectPlayHeaders
            };
        }
        return source.TranscodingUrl is { } transcoding
            ? Stream(client.AbsoluteUrl(transcoding), StreamMethod.Transcode)
            : throw new PlaybackResolveException(PlaybackResolveErrorKind.Unsupported);
    }

    /// <summary>原文件静态串流（不经转码），供直放内核使用。已是直放时原样返回。</summary>
    /// <exception cref="PlaybackResolveException">原盘不能直放。</exception>
    public static ResolvedStream OriginalFileStream(ResolvedStream stream, MediaItem item, MediaServerClient client)
    {
        if (stream.Method != StreamMethod.Transcode) return stream;
        if (stream.MediaSource.IsDiscImage) throw new PlaybackResolveException(PlaybackResolveErrorKind.DiscNeedsServer);
        return stream with
        {
            Url = client.DirectStreamUrl(item.Id, stream.MediaSource.Id, stream.PlaySessionId, FirstContainer(stream.MediaSource)),
            Method = StreamMethod.DirectPlay,
            BurnedSubtitleIndex = null,
            HttpHeaders = stream.MediaSource.DirectPlayHeaders
        };
    }

    /// <summary>
    /// 选择下载流：原画下载原文件；限定码率时，原文件码率不超过上限且可直放则仍下载原文件，否则下载转码 HLS。
    /// 原盘的原文件是 ISO / 文件夹，离线播放不了，总是下载服务器转封装的 HLS。
    /// </summary>
    /// <param name="audioStreamIndex">转码下载要保留的音轨；null 为服务器默认音轨。原文件包含全部音轨，不受影响。</param>
    /// <exception cref="ApiException">PlaybackInfo 请求失败。</exception>
    /// <exception cref="PlaybackResolveException">没有媒体源，或需要转码但服务器没有给出转码地址。</exception>
    public static async Task<DownloadSource> ResolveDownloadAsync(
        MediaItem item, MediaServerClient client, DownloadQuality quality, PlaybackCapabilities capabilities, DeviceProfileKind profile,
        int? audioStreamIndex = null, CancellationToken cancellationToken = default)
    {
        var limited = capabilities;
        if (quality.MaxBitrate() is { } limit) limited = limited with { MaxStreamingBitrate = limit };
        if (quality.MaxWidth() is { } maxWidth)
        {
            limited = limited with { MaxVideoWidth = limited.MaxVideoWidth is { } existingW ? Math.Min(existingW, maxWidth) : maxWidth };
        }
        if (quality.MaxHeight() is { } maxHeight)
        {
            limited = limited with { MaxVideoHeight = limited.MaxVideoHeight is { } existingH ? Math.Min(existingH, maxHeight) : maxHeight };
        }
        var info = await client.PlaybackInfoAsync(item.Id, limited, profile, audioStreamIndex: audioStreamIndex, cancellationToken: cancellationToken).ConfigureAwait(false);
        var source = info.MediaSources.FirstOrDefault() ?? throw new PlaybackResolveException(PlaybackResolveErrorKind.NoMediaSource);
        var container = FirstContainer(source) ?? "mkv";
        var withinLimit = quality.MaxBitrate() is not { } max || (source.Bitrate ?? int.MaxValue) <= max;
        var withinResolution = quality.MaxHeight() is not { } limitHeight
            || source.VideoStream?.Height is not { } sourceHeight || sourceHeight <= 0 || sourceHeight <= limitHeight;
        if (!source.IsDiscImage && (quality == DownloadQuality.Original || (source.SupportsDirectPlay && withinLimit && withinResolution)))
        {
            return new DownloadSource(client.DirectStreamUrl(item.Id, source.Id, info.PlaySessionId, container), false, container, null);
        }
        return source.TranscodingUrl is { } relative
            ? new DownloadSource(client.AbsoluteUrl(relative), true, "m3u8", info.PlaySessionId)
            : throw new PlaybackResolveException(PlaybackResolveErrorKind.Unsupported);
    }

    /// <summary>
    /// 拖动预览用的独立低码率流（主播放为服务器转码 / 转封装 HLS 时使用）。单独请求 PlaybackInfo 得到新的 PlaySessionId，
    /// 服务器为其启动独立的转码进程，预览的随机 seek 不会打断主播放的转码会话。调用方负责在结束时停止该会话的转码。
    /// </summary>
    /// <exception cref="ApiException">PlaybackInfo 请求失败。</exception>
    /// <exception cref="PlaybackResolveException">没有媒体源或无法得到预览流。</exception>
    public static async Task<ResolvedStream> ResolvePreviewAsync(
        MediaItem item, MediaServerClient client, string? mediaSourceId, CancellationToken cancellationToken = default)
    {
        // H.264 / SDR / 2 声道 / 低码率：让服务器输出小分片以加快 seek 后的首帧。
        var capabilities = new PlaybackCapabilities
        {
            SupportsAV1 = false, SupportsHEVC = false, SupportsDolbyVision = false, SupportsHDR10 = false, MaxAudioChannels = 2,
            MaxStreamingBitrate = PreviewBitrate
        };
        var info = await client.PlaybackInfoAsync(item.Id, capabilities, DeviceProfileKind.MediaPlayer, mediaSourceId, cancellationToken: cancellationToken, bypassCache: true).ConfigureAwait(false);
        var source = info.MediaSources.FirstOrDefault(candidate => candidate.Id == mediaSourceId) ?? info.MediaSources.FirstOrDefault()
            ?? throw new PlaybackResolveException(PlaybackResolveErrorKind.NoMediaSource);
        if (source.TranscodingUrl is { } relative)
        {
            return new ResolvedStream { Url = client.AbsoluteUrl(relative), Method = StreamMethod.Transcode, MediaSource = source, PlaySessionId = info.PlaySessionId };
        }
        if (source.SupportsDirectPlay && !source.IsDiscImage)
        {
            return new ResolvedStream
            {
                Url = client.DirectStreamUrl(item.Id, source.Id, info.PlaySessionId, FirstContainer(source)), Method = StreamMethod.DirectPlay,
                MediaSource = source, PlaySessionId = info.PlaySessionId, HttpHeaders = source.DirectPlayHeaders
            };
        }
        throw new PlaybackResolveException(PlaybackResolveErrorKind.Unsupported);
    }
}
