using System.Text.Json;
using System.Net.Http.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>停止本设备指定播放会话的编码；不会使用仅设备级别的广域停止，失败和取消直接传播。</summary>
    /// <param name="offer">已经提交过转换取流的会话，必须包含非空 PlaySessionId。</param>
    /// <param name="source">该会话实际播放的转换源，直放调用为使用错误。</param>
    /// <param name="cancellationToken">取消信号；单次清理最多 10 秒，窗口关闭时传独立于起播的信号。</param>
    /// <returns>服务器 2xx 确认后完成；不会自动重试，也不把 404 或权限错误当成功。</returns>
    public async Task StopEncodingAsync(PlaybackOffer offer, PlaybackSource source, CancellationToken cancellationToken)
    {
        if (GetPlaybackMethod(offer, source) == PlaybackMethod.DirectPlay || string.IsNullOrWhiteSpace(offer.PlaySessionId))
            throw new ArgumentException("停止编码需要明确的转码播放会话。", nameof(offer));
        var query = Query(new Dictionary<string, string> { ["DeviceId"] = DeviceId, ["PlaySessionId"] = offer.PlaySessionId });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"Videos/ActiveEncodings?{query}");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"停止编码失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
    }

    /// <summary>向固定服务器会话报告开始、进度或停止；服务端确认前不假定已同步，不重试写请求。</summary>
    /// <param name="offer">本次播放绑定的条目和服务端会话。</param>
    /// <param name="source">本次明确选择的媒体源。</param>
    /// <param name="eventName">仅允许 Playing、Progress、Stopped。</param>
    /// <param name="positionTicks">非负播放位置，100ns 单位。</param>
    /// <param name="isPaused">当前实际暂停状态。</param>
    /// <param name="canSeek">当前引擎实际报告的定位能力，不能根据文件类型或服务端转码许可推定。</param>
    /// <param name="cancellationToken">终止请求的取消信号；单次上报最多 10 秒。</param>
    /// <returns>2xx 确认后完成，网络及服务端错误直接传播。</returns>
    public async Task ReportPlaybackAsync(PlaybackOffer offer, PlaybackSource source, string eventName,
        long positionTicks, bool isPaused, bool canSeek, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(positionTicks);
        if (!offer.Sources.Contains(source)) throw new InvalidOperationException("媒体源不属于当前播放会话。");
        var endpoint = eventName switch
        {
            "Playing" => "Sessions/Playing", "Progress" => "Sessions/Playing/Progress",
            "Stopped" => "Sessions/Playing/Stopped", _ => throw new ArgumentException("未知播放事件。", nameof(eventName))
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { offer.ItemId, offer.PlaySessionId, MediaSourceId = source.Id,
                PositionTicks = positionTicks, IsPaused = isPaused, PlayMethod = GetPlaybackMethod(offer, source).ToString(), CanSeek = canSeek }, options: JsonSerializerOptions.Default)
        };
        // 成功响应通常为 204，不能作为 JSON 解析；失败只暴露状态码，不读取服务端错误正文。
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"播放上报失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
    }

    /// <summary>协商 MPV 直放、直传和 HLS 视频转换或明确请求的 MP3 音频；不自动打开直播，实际取流才启动编码。</summary>
    /// <param name="userId">当前客户端绑定账号的用户 ID。</param>
    /// <param name="itemId">用户选择的电影、单集或音频 ID。</param>
    /// <param name="cancellationToken">离开详情页时取消。</param>
    /// <param name="compatibleAudio">仅对 Audio/AudioBook 传 true，声明 MP3 320 kbps 双声道转码能力。</param>
    /// <param name="videoRequest">视频码率与兼容转换偏好；音频调用保持 null。</param>
    /// <param name="trackSelection">固定版本的音轨/字幕索引；字幕 -1 关闭。版本或轨道消失时失败，不改选其他版本。</param>
    /// <returns>所有媒体源及会话 ID；无源、服务端错误或不完整身份时抛异常。</returns>
    public async Task<PlaybackOffer> GetPlaybackOfferAsync(string userId, string itemId, CancellationToken cancellationToken, bool compatibleAudio = false, VideoPlaybackRequest? videoRequest = null, PlaybackTrackSelection? trackSelection = null)
    {
        videoRequest ??= new();
        if (trackSelection is not null && (string.IsNullOrWhiteSpace(trackSelection.MediaSourceId) || trackSelection.AudioIndex is < 0 || trackSelection.SubtitleIndex is < -1))
            throw new ArgumentException("轨道选择无效。", nameof(trackSelection));
        if (videoRequest.MaxBitrate is <= 0) throw new ArgumentOutOfRangeException(nameof(videoRequest));
        if (compatibleAudio && videoRequest != new VideoPlaybackRequest()) throw new ArgumentException("音频不能使用视频请求设置。", nameof(videoRequest));
        // 兼容音频明确禁用直放；否则服务器可能因源本身可直放而不返回转码许可。
        using var json = await SendAsync(HttpMethod.Post, $"Items/{Segment(itemId)}/PlaybackInfo", new
        {
            UserId = userId, DeviceId, IsPlayback = true, AutoOpenLiveStream = false, StartTimeTicks = 0,
            MediaSourceId = trackSelection?.MediaSourceId, AudioStreamIndex = trackSelection?.AudioIndex, SubtitleStreamIndex = trackSelection?.SubtitleIndex,
            MaxStreamingBitrate = videoRequest.MaxBitrate,
            EnableDirectPlay = !compatibleAudio && !videoRequest.ForceTranscoding,
            EnableDirectStream = !compatibleAudio && !videoRequest.ForceTranscoding, EnableTranscoding = true,
            AllowVideoStreamCopy = !videoRequest.ForceTranscoding, AllowAudioStreamCopy = !compatibleAudio && !videoRequest.ForceTranscoding,
            DeviceProfile = new
            {
                Name = "Vela for Windows MPV", SupportedMediaTypes = compatibleAudio ? "Audio" : "Video,Audio",
                // 原质量模式显式不设客户端码率上限；省略字段会继承服务端 8 Mbps 默认值，误拒绝高码率直放。
                // null 不绕过服务端账号或网络策略，实际许可仍以 PlaybackInfo 返回值为准。
                MaxStreamingBitrate = videoRequest.MaxBitrate, MaxStaticBitrate = videoRequest.MaxBitrate, MaxStaticMusicBitrate = (int?)null,
                MusicStreamingTranscodingBitrate = 320000,
                TranscodingProfiles = compatibleAudio ? new object[]
                {
                    new { Type = "Audio", Container = "mp3", AudioCodec = "mp3", Protocol = "http", Context = "Streaming", MaxAudioChannels = "2" }
                } : new object[]
                {
                    new { Type = "Video", Container = "ts", VideoCodec = "h264", AudioCodec = "aac,mp3,ac3,eac3", Protocol = "hls", Context = "Streaming", EnableSubtitlesInManifest = true },
                    new { Type = "Audio", Container = "mp3", AudioCodec = "mp3", Protocol = "http", Context = "Streaming", MaxAudioChannels = "2" }
                },
                DirectPlayProfiles = compatibleAudio || videoRequest.ForceTranscoding ? [] : new object[]
                {
                    new { Type = "Video", Container = "mkv,mp4,m4v,mov,webm,avi,ts,m2ts,mpeg,mpg" },
                    new { Type = "Audio", Container = "mp3,flac,m4a,aac,ogg,opus,wav,alac" }
                },
                // MPV 从原容器读取文字及图像字幕；缺少 Embed 声明会让服务端要求烧录，阻断原质量播放。
                // 原文件保留 Embed；转换允许抽取文字字幕，图像字幕在用户选择后可由服务端烧录。
                SubtitleProfiles = compatibleAudio ? [] : new[]
                {
                    "srt", "subrip", "ass", "ssa", "vtt", "webvtt", "mov_text", "text",
                    "dvdsub", "pgs", "pgssub", "vobsub"
                }.Select(format => new { Format = format, Method = "Embed" })
                    .Concat(new[] { "srt", "subrip", "ass", "ssa", "vtt", "webvtt" }.Select(format => new { Format = format, Method = "External" }))
                    .Concat(new[] { "dvdsub", "pgs", "pgssub", "vobsub" }.Select(format => new { Format = format, Method = "Encode" })).ToArray()
            }
        }, cancellationToken);
        var root = json.RootElement;
        if (Text(root, "ErrorCode").Length > 0) throw new InvalidDataException("服务器拒绝播放协商。");
        var sourceDtos = root.GetProperty("MediaSources");
        var sources = sourceDtos.EnumerateArray().Select(source => new PlaybackSource(
            Required(source, "Id"), Text(source, "Name"), Boolean(source, "SupportsDirectPlay") == true,
            Boolean(source, "RequiresOpening") == true, sourceDtos.GetArrayLength() == 1 && UseOriginalFile(source),
            IsStrm(source), RemoteUri(Text(source, "Path")))
            {
                CanDirectStream = Boolean(source, "SupportsDirectStream") == true,
                TranscodingUrl = OptionalText(source, "TranscodingUrl"),
                DefaultAudioStreamIndex = Integer(source, "DefaultAudioStreamIndex"),
                DefaultSubtitleStreamIndex = Integer(source, "DefaultSubtitleStreamIndex"),
                Tracks = Elements(source, "MediaStreams").Where(stream => Text(stream, "Type") is "Audio" or "Subtitle")
                    .Select(stream => new PlaybackTrack(Integer(stream, "Index") ?? throw new InvalidDataException("轨道缺少索引。"),
                        Text(stream, "Type"), OptionalText(stream, "DisplayTitle") ?? OptionalText(stream, "Title") ?? OptionalText(stream, "Language") ?? "轨道",
                        OptionalText(stream, "Language"), OptionalText(stream, "Title"), OptionalText(stream, "Codec"),
                        Integer(stream, "Channels") is > 0 ? Integer(stream, "Channels") : null,
                        Boolean(stream, "IsForced") == true, Boolean(stream, "IsExternal") == true)
                        { DeliveryMethod = OptionalText(stream, "DeliveryMethod") }).ToArray(),
                CanTranscode = Boolean(source, "SupportsTranscoding") == true,
                TranscodeReasons = Strings(source, "TranscodeReasons"),
                ExternalSubtitles = Elements(source, "MediaStreams")
                    .Where(stream => Text(stream, "Type") == "Subtitle" && (Boolean(stream, "IsExternal") == true || Text(stream, "DeliveryMethod") == "External"))
                    .Where(stream => Text(stream, "Codec").ToLowerInvariant() is "srt" or "subrip" or "ass" or "ssa" or "vtt" or "webvtt")
                    .Select(stream => new PlaybackSubtitle(Integer(stream, "Index") ?? throw new InvalidDataException("字幕缺少索引。"),
                        OptionalText(stream, "DisplayTitle") ?? OptionalText(stream, "Language") ?? "外部字幕",
                        Text(stream, "Codec"), OptionalText(stream, "DeliveryUrl"))).ToArray()
            }).ToArray();
        if (sources.Length == 0) throw new InvalidDataException("服务器没有返回可用媒体源。");
        if (sources.Any(source => source.Tracks.Any(track => track.Index < 0) || source.Tracks.GroupBy(track => track.Index).Any(group => group.Count() > 1)))
            throw new InvalidDataException("服务器轨道索引无效或重复。");
        if (trackSelection is not null)
        {
            var selected = sources.SingleOrDefault(source => source.Id == trackSelection.MediaSourceId) ?? throw new InvalidDataException("所选媒体版本已不可用。");
            if (trackSelection.AudioIndex is { } audio && !selected.Tracks.Any(track => track.Type == "Audio" && track.Index == audio) ||
                trackSelection.SubtitleIndex is >= 0 && !selected.Tracks.Any(track => track.Type == "Subtitle" && track.Index == trackSelection.SubtitleIndex))
                throw new InvalidDataException("所选轨道已不可用。");
        }
        return new PlaybackOffer(itemId, Required(root, "PlaySessionId"), sources) { CompatibleAudio = compatibleAudio, VideoRequest = videoRequest, TrackSelection = trackSelection };
    }

    /// <summary>为明确选定版本构建服务器静态流地址；令牌仅存在返回 URI 内存中，禁止写日志。</summary>
    /// <param name="offer">当前客户端为所选条目获取的协商结果。</param>
    /// <param name="source">必须来自 offer.Sources 且允许直接播放，不支持直播打开。</param>
    /// <param name="audioOnly">音频条目为 true，电影与单集为 false。</param>
    /// <returns>包含访问令牌的 HTTP(S) 媒体 URI；只能传给本地播放组件，不能展示或保存。</returns>
    public Uri GetDirectStreamUri(PlaybackOffer offer, PlaybackSource source, bool audioOnly)
    {
        if (GetPlaybackMethod(offer, source) != PlaybackMethod.DirectPlay)
            throw new InvalidOperationException("该版本当前无法直接播放，需转码或直播流程。");
        // 使用单次 URL 认证而非引擎全局认证头，防止 HTTP 重定向把固定认证头转发给其他来源。
        var token = _token ?? throw new InvalidOperationException("播放需要已认证客户端。");
        var query = Query(new Dictionary<string, string>
        {
            ["Static"] = "true", ["MediaSourceId"] = source.Id,
            ["PlaySessionId"] = offer.PlaySessionId, ["DeviceId"] = DeviceId, [TokenQueryParameter] = token
        });
        var path = source.UseOriginalFile ? $"Items/{Segment(offer.ItemId)}/Download"
            : $"{(audioOnly ? "Audio" : "Videos")}/{Segment(offer.ItemId)}/stream";
        return new Uri(BaseUri, $"{path}?{query}");
    }

    /// <summary>构建源应用 MP3 兼容音频端点；只接受明确协商且服务器允许转码的当前版本。</summary>
    /// <param name="offer">音频兼容协商结果；视频不得使用此方法。</param>
    /// <param name="source">属于该会话并允许转码的版本，不自动打开直播。</param>
    /// <returns>仅供 MPV 内存使用的含令牌 URI；非法模式、版本或权限在取流前抛错。</returns>
    public Uri GetCompatibleAudioStreamUri(PlaybackOffer offer, PlaybackSource source)
    {
        if (!offer.CompatibleAudio || GetPlaybackMethod(offer, source) != PlaybackMethod.Transcode)
            throw new InvalidOperationException("服务器未允许当前版本的兼容音频转码。");
        // 始终在固定服务器上请求编码，不把服务器令牌发给源的远程地址。
        var token = _token ?? throw new InvalidOperationException("播放需要已认证客户端。");
        var query = Query(new Dictionary<string, string>
        {
            ["Static"] = "false", ["MediaSourceId"] = source.Id, ["PlaySessionId"] = offer.PlaySessionId,
            ["DeviceId"] = DeviceId, ["AudioCodec"] = "mp3", ["AudioBitRate"] = "320000",
            ["MaxAudioChannels"] = "2", [TokenQueryParameter] = token
        });
        if (offer.TrackSelection?.AudioIndex is { } audioIndex) query += "&AudioStreamIndex=" + audioIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new Uri(BaseUri, $"Audio/{Segment(offer.ItemId)}/stream.mp3?{query}");
    }

    /// <summary>解析实际媒体地址；STRM 只读取有限文本，远程地址不携带 Jellyfin/Emby 认证头。</summary>
    /// <param name="offer">固定条目的协商结果。</param>
    /// <param name="source">明确选择的版本。</param>
    /// <param name="audioOnly">音频条目使用 Audio 静态端点。</param>
    /// <param name="cancellationToken">起播取消信号。</param>
    /// <returns>仅供本地播放器使用的媒体 URI；空/坏 STRM 或不支持的多版本 STRM 抛错。</returns>
    public async Task<Uri> ResolveDirectStreamAsync(PlaybackOffer offer, PlaybackSource source, bool audioOnly, CancellationToken cancellationToken)
    {
        if (GetPlaybackMethod(offer, source) != PlaybackMethod.DirectPlay) throw new InvalidOperationException("媒体源不属于当前可直播放会话。");
        if (source.RemoteUri is not null) return source.RemoteUri;
        if (!source.IsStrm) return GetDirectStreamUri(offer, source, audioOnly);
        if (offer.Sources.Count != 1) throw new NotSupportedException("多版本 STRM 缺少明确源地址，不能使用默认下载端点猜测版本。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"Items/{Segment(offer.ItemId)}/Download");
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 65535);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("STRM 地址读取失败。", null, response.StatusCode);
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
        if (contentType.StartsWith("video/") || contentType.StartsWith("audio/"))
            throw new InvalidDataException("STRM 下载端点返回媒体而非地址文本。");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var buffer = new byte[65537];
        var length = 0;
        // 不依赖服务器 Range 行为；读取上限包含一个探测字节，避免截断长 URL 后请求错误目标。
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), timeout.Token);
            if (read == 0) break;
            length += read;
        }
        if (length == buffer.Length) throw new InvalidDataException("STRM 地址文件超出 64 KiB 限制。");
        var lines = System.Text.Encoding.UTF8.GetString(buffer, 0, length).TrimStart('\uFEFF').Split('\n');
        foreach (var line in lines)
        {
            var candidate = line.Trim().Trim('"');
            if (candidate.Length == 0 || candidate.StartsWith('#')) continue;
            return RemoteUri(candidate) ?? throw new InvalidDataException("STRM 只能包含 HTTP(S) 媒体地址。");
        }
        throw new InvalidDataException("STRM 没有媒体地址。");
    }

    /// <summary>验证服务器返回的远程媒体地址；不允许 URL userinfo 或非 HTTP 协议。</summary>
    /// <param name="value">服务端媒体路径或 STRM 地址行。</param>
    /// <returns>合法 HTTP(S) URI；普通文件路径及不合法地址返回 null。</returns>
    private static Uri? RemoteUri(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 ? uri : null;

    /// <summary>根据 Vela 的容器、路径和名称规则识别 STRM。</summary>
    /// <param name="source">原始媒体源 DTO。</param>
    /// <returns>是否为远程地址容器。</returns>
    private static bool IsStrm(JsonElement source) => Text(source, "Container").Equals("strm", StringComparison.OrdinalIgnoreCase) ||
        Text(source, "Path").Split('?')[0].EndsWith(".strm", StringComparison.OrdinalIgnoreCase) ||
        Text(source, "Name").EndsWith(".strm", StringComparison.OrdinalIgnoreCase);

    /// <summary>沿用 Vela 原文件取流规则：普通本地文件保留容器轨道，远程/STRM/已知云挂载交给 stream。</summary>
    /// <param name="source">服务器媒体源 DTO；路径仅在本方法判断，不返回或记录。</param>
    /// <returns>是否可选原文件端点；调用方还必须确保没有多版本歧义。</returns>
    private static bool UseOriginalFile(JsonElement source)
    {
        if (Boolean(source, "SupportsDirectPlay") != true || Boolean(source, "IsRemote") == true) return false;
        var path = Text(source, "Path").ToLowerInvariant();
        // 部分服务端会隐去本地路径；沿用 Vela：没有远程/STRM/云挂载证据的单版本直播放走原文件端点。
        if (path.StartsWith("http://") || path.StartsWith("https://")) return false;
        if (Text(source, "Container").Equals("strm", StringComparison.OrdinalIgnoreCase) ||
            path.Split('?')[0].EndsWith(".strm") || Text(source, "Name").EndsWith(".strm", StringComparison.OrdinalIgnoreCase)) return false;
        return !new[] { "/115open", "/mnt/115", "clouddrive", "/openlist", "/alist/" }.Any(path.Contains);
    }
}
