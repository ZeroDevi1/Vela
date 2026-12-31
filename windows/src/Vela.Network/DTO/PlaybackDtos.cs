using Vela.Core;

namespace Vela.Network;

internal sealed record PlaybackInfoBody
{
    public required string UserId { get; init; }
    public required int MaxStreamingBitrate { get; init; }
    public required long StartTimeTicks { get; init; }
    public string? MediaSourceId { get; init; }
    public int? AudioStreamIndex { get; init; }
    /// <summary>默认 -1（不选字幕）：否则服务器可能按用户偏好选中图形字幕并强制烧录转码。</summary>
    public int SubtitleStreamIndex { get; init; } = -1;
    public required DeviceProfile DeviceProfile { get; init; }
    public bool EnableDirectPlay => true;
    public bool EnableDirectStream => true;
    public bool EnableTranscoding => true;
    /// <summary>允许视频流复制：HEVC / DV 只需转封装成 HLS，不触发服务器重编码。</summary>
    public bool AllowVideoStreamCopy => true;
    public bool AllowAudioStreamCopy => true;
    public bool AutoOpenLiveStream => true;
}

public sealed record PlaybackInfoResponse
{
    public IReadOnlyList<MediaSourceInfo> MediaSources { get; init => field = value ?? []; } = [];
    public string? PlaySessionId { get; init; }
}

public sealed record MediaSourceInfo
{
    public required string Id { get; init; }
    public string? Name { get; init; }
    public string? Path { get; init; }
    /// <summary><c>File</c> / <c>Http</c> 等；STRM 条目通常是 <c>Http</c>。</summary>
    public string? Protocol { get; init; }
    public string? Container { get; init; }
    public long? Size { get; init; }
    public int? Bitrate { get; init; }
    public bool SupportsDirectPlay { get; init; }
    public bool SupportsDirectStream { get; init; }
    public bool SupportsTranscoding { get; init; }
    /// <summary>服务器决定转码 / 转封装时给出的相对 URL（已含 PlaySessionId 等参数）。</summary>
    public string? TranscodingUrl { get; init; }
    public bool? IsRemote { get; init; }
    public long? RunTimeTicks { get; init; }
    public IReadOnlyList<MediaStreamInfo> MediaStreams { get; init => field = value ?? []; } = [];
    /// <summary>服务器按用户语言偏好选出的默认音轨（<c>MediaStream.Index</c>）。</summary>
    public int? DefaultAudioStreamIndex { get; init; }
    /// <summary>服务器选出的默认字幕；null 或 -1 表示默认不显示。</summary>
    public int? DefaultSubtitleStreamIndex { get; init; }
    /// <summary><c>VideoFile</c> / <c>Iso</c> / <c>Dvd</c> / <c>BluRay</c>（原盘文件夹或镜像）。</summary>
    public string? VideoType { get; init; }
    /// <summary>镜像类型：<c>Dvd</c> / <c>BluRay</c>；非镜像为 null。</summary>
    public string? IsoType { get; init; }
    /// <summary>STRM / 外部流媒体要求的 HTTP 请求头（如 User-Agent / Referer）。</summary>
    public IReadOnlyDictionary<string, string>? RequiredHttpHeaders { get; init; }

    /// <summary>供 STRM / 115 等 302 直链使用的默认浏览器 User-Agent，与 Android/Apple 保持一致，避免 CDN 校验 UA 不一致触发 403。</summary>
    public const string DefaultStrmUserAgent =
        "Mozilla/5.0 (Linux; Android 13) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Mobile Safari/537.36";

    /// <summary>是否为 STRM 或远程 HTTP 媒体源。</summary>
    public bool IsStrmSource
    {
        get
        {
            var lowerContainer = (Container ?? "").ToLowerInvariant();
            var lowerPath = (Path ?? "").Split('?', 2)[0].ToLowerInvariant();
            var lowerName = (Name ?? "").ToLowerInvariant();
            return lowerContainer == "strm"
                || lowerPath.EndsWith(".strm", StringComparison.Ordinal)
                || lowerName.EndsWith(".strm", StringComparison.Ordinal)
                || (string.Equals(Protocol, "Http", StringComparison.OrdinalIgnoreCase) && IsRemote == true);
        }
    }

    /// <summary>STRM 原始直放时应附带的 HTTP 请求头：保留服务端声明的 <see cref="RequiredHttpHeaders"/>，缺省补齐固定浏览器 User-Agent。</summary>
    public IReadOnlyDictionary<string, string> StrmPlaybackHeaders
    {
        get
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (RequiredHttpHeaders is not null)
            {
                foreach (var (key, value) in RequiredHttpHeaders) headers[key] = value;
            }
            if (!headers.ContainsKey("User-Agent")) headers["User-Agent"] = DefaultStrmUserAgent;
            return headers;
        }
    }

    /// <summary>所有直放流（含挂载盘 302 直链、ISO 拆包、缩略图预览与下一集预加载）统一使用的请求头，确保共用同一服务端 302 缓存。</summary>
    public IReadOnlyDictionary<string, string> DirectPlayHeaders => StrmPlaybackHeaders;

    private static string CleanPath(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var withoutFragment = raw.Split('#', 2)[0];
        var withoutQuery = withoutFragment.Split('?', 2)[0];
        string decoded;
        try { decoded = Uri.UnescapeDataString(withoutQuery); }
        catch (UriFormatException) { decoded = withoutQuery; }
        return decoded.ToLowerInvariant().Replace('\\', '/');
    }

    /// <summary>是否为单文件 ISO 镜像（含 STRM 指向的 <c>.iso</c> 远程直链，忽略 URL 查询参数）。</summary>
    /// <summary>
    /// 单文件 ISO 镜像（不含目录结构的 BDMV / VIDEO_TS，以及未指明具体 ISO 文件路径/容器的裸 <see cref="IsoType"/>）。
    /// 此类镜像可通过本地 HTTP Range 代理按 UDF / ISO-9660 拆出主片 <c>.m2ts</c> / <c>.vob</c> 供直放与任意拖拽。
    /// </summary>
    public bool IsIsoImage
    {
        get
        {
            if (string.Equals(VideoType, "iso", StringComparison.OrdinalIgnoreCase)) return true;
            var containers = (Container ?? "").ToLowerInvariant().Split(',').Select(name => name.Trim());
            if (containers.Any(name => name == "iso")) return true;
            if (CleanPath(Path).EndsWith(".iso", StringComparison.Ordinal)) return true;
            return IsoType is not null
                && string.Equals(Protocol, "Http", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(Path, UriKind.Absolute, out var uri)
                && uri.Scheme is "http" or "https";
        }
    }

    /// <summary>
    /// 蓝光 / DVD 原盘（BDMV、VIDEO_TS 文件夹或 ISO 镜像）。单文件 ISO 优先由本地 Range 代理拆出主片，
    /// 目录类或加密原盘交由服务器读取后转封装 / 转码。服务器字段缺失时按容器与去查询参数后的路径判断。
    /// </summary>
    public bool IsDiscImage
    {
        get
        {
            if (IsIsoImage) return true;
            if (IsoType is not null) return true;
            if (VideoType?.ToLowerInvariant() is "dvd" or "bluray") return true;
            var containers = (Container ?? "").ToLowerInvariant().Split(',').Select(name => name.Trim());
            if (containers.Any(name => name is "bluray" or "dvd" or "bdmv")) return true;
            var path = CleanPath(Path);
            return path.EndsWith("/bdmv", StringComparison.Ordinal)
                || path.Contains("/bdmv/", StringComparison.Ordinal)
                || path.EndsWith("/video_ts", StringComparison.Ordinal)
                || path.Contains("/video_ts/", StringComparison.Ordinal);
        }
    }

    public MediaStreamInfo? VideoStream => MediaStreams.FirstOrDefault(stream => stream.Type == "Video");
    public IReadOnlyList<MediaStreamInfo> AudioStreams => [.. MediaStreams.Where(stream => stream.Type == "Audio")];
    public IReadOnlyList<MediaStreamInfo> SubtitleStreams => [.. MediaStreams.Where(stream => stream.Type == "Subtitle")];
}

public sealed record MediaStreamInfo
{
    public required int Index { get; init; }
    /// <summary><c>Video</c> / <c>Audio</c> / <c>Subtitle</c>。</summary>
    public required string Type { get; init; }
    public string? Codec { get; init; }
    /// <summary>封装层的编码标签，例如 HEVC 的 <c>hvc1</c> / <c>hev1</c>。</summary>
    public string? CodecTag { get; init; }
    public string? Profile { get; init; }
    public int? BitDepth { get; init; }
    public double? Level { get; init; }
    public string? Title { get; init; }
    public int? BitRate { get; init; }
    public double? RealFrameRate { get; init; }
    public string? AspectRatio { get; init; }
    public string? PixelFormat { get; init; }
    public bool? IsInterlaced { get; init; }
    public string? ChannelLayout { get; init; }
    public int? SampleRate { get; init; }
    public string? Language { get; init; }
    public string? DisplayTitle { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    /// <summary><c>SDR</c> / <c>HDR10</c> / <c>HDR10Plus</c> / <c>DOVI</c> / <c>DOVIWithHDR10</c> / <c>HLG</c> 等（Jellyfin 10.9+）。</summary>
    public string? VideoRangeType { get; init; }
    /// <summary>Emby / 旧版 Jellyfin：<c>SDR</c> / <c>HDR</c>，不区分具体格式。</summary>
    public string? VideoRange { get; init; }
    /// <summary>Emby：<c>Hdr10</c> / <c>Hdr10Plus</c> / <c>DolbyVision</c> / <c>HyperLogGamma</c> 等（Jellyfin 无此字段）。</summary>
    public string? ExtendedVideoType { get; init; }
    /// <summary>传递函数：<c>smpte2084</c>（PQ，HDR10 / 杜比视界）、<c>arib-std-b67</c>（HLG）、<c>bt709</c>（SDR）。</summary>
    public string? ColorTransfer { get; init; }
    /// <summary>Jellyfin：杜比视界 Profile（5 / 7 / 8 …）。</summary>
    public int? DvProfile { get; init; }
    /// <summary>Emby：杜比视界细分类型，如 <c>DoviProfile81</c>（Profile 8.1）、<c>DoviProfile76</c>、<c>DoviProfile50</c>。</summary>
    public string? ExtendedVideoSubType { get; init; }
    public int? Channels { get; init; }
    public bool? IsDefault { get; init; }
    public bool? IsExternal { get; init; }
    public bool? IsForced { get; init; }
    /// <summary>外挂字幕等流的文件路径。</summary>
    public string? Path { get; init; }
    /// <summary>服务器判定的文本字幕（可转 WebVTT）；图形字幕（PGS / VobSub）只能烧录或由内核渲染。</summary>
    public bool? IsTextSubtitleStream { get; init; }

    /// <summary>杜比视界 Profile；不是杜比视界或服务器未给出时为 null。</summary>
    public int? DolbyVisionProfile
    {
        get
        {
            if (DvProfile is > 0) return DvProfile;
            const string prefix = "doviprofile";
            var subType = ExtendedVideoSubType?.ToLowerInvariant();
            if (subType is null || !subType.StartsWith(prefix, StringComparison.Ordinal)) return null;
            var digits = new string([.. subType[prefix.Length..].TakeWhile(char.IsAsciiDigit)]);
            if (digits.Length == 0) return null;
            // 末位是兼容 ID（81 → Profile 8 / 兼容 1）；Profile 10 写作 101 / 102 等三位数。
            return int.Parse(digits.Length >= 2 ? digits[..^1] : digits, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>音轨是否为杜比全景声（服务器在 Profile / 标题中注明，如 <c>Dolby Digital Plus + Dolby Atmos</c>）。</summary>
    public bool IsDolbyAtmos =>
        new[] { Profile, DisplayTitle, Title }.Any(text => text?.Contains("atmos", StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>是否文本字幕；服务器未给 <see cref="IsTextSubtitleStream"/> 时按编码判断。</summary>
    public bool IsTextSubtitle => IsTextSubtitleStream
        ?? Codec?.ToLowerInvariant() is not ("pgssub" or "pgs" or "hdmv_pgs_subtitle" or "dvdsub" or "dvd_subtitle" or "dvbsub" or "dvb_subtitle" or "vobsub");

    /// <summary>音轨 / 字幕的展示信息（中文语言名、采样率、码率、标记）；视频流返回 null。</summary>
    public TrackLabel? TrackLabel
    {
        get
        {
            TrackKind kind;
            switch (Type)
            {
                case "Audio": kind = TrackKind.Audio; break;
                case "Subtitle": kind = TrackKind.Subtitle; break;
                default: return null;
            }
            return TrackLabelFormatter.Label(new TrackAttributes
            {
                Kind = kind, Index = Index, Language = Language, Title = Title, DisplayTitle = DisplayTitle, Codec = Codec,
                Channels = Channels, ChannelLayout = ChannelLayout, SampleRate = SampleRate, BitRate = BitRate,
                IsDefault = IsDefault ?? false, IsForced = IsForced ?? false, IsExternal = IsExternal ?? false, Path = Path
            });
        }
    }
}

/// <summary>一次播放上报所需的状态快照。</summary>
/// <param name="Position">当前位置，单位秒。</param>
/// <param name="PlayMethod"><c>DirectPlay</c> / <c>DirectStream</c> / <c>Transcode</c>。</param>
public sealed record PlaybackReportState(
    string ItemId, string MediaSourceId, string? PlaySessionId, double Position, bool IsPaused, string PlayMethod,
    int? AudioStreamIndex, int? SubtitleStreamIndex);
