using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>按选定源的许可决定取流及上报方式；不通过远程地址绕过服务器禁止直放的策略。</summary>
    /// <param name="offer">固定条目的协商结果。</param>
    /// <param name="source">属于该会话的已选版本。</param>
    /// <returns>可执行的播放方式；无许可、需打开直播或缺少转换地址时抛错。</returns>
    public PlaybackMethod GetPlaybackMethod(PlaybackOffer offer, PlaybackSource source)
    {
        if (!offer.Sources.Contains(source)) throw new ArgumentException("媒体源不属于当前会话。", nameof(source));
        if (offer.TrackSelection is { } selection && selection.MediaSourceId != source.Id)
            throw new ArgumentException("轨道请求属于另一个媒体版本。", nameof(source));
        if (source.RequiresOpening) throw new NotSupportedException("该版本需要打开直播流。");
        if (offer.CompatibleAudio)
            return source.CanTranscode ? PlaybackMethod.Transcode : throw new NotSupportedException("服务器未允许兼容音频转换。");
        if (source.CanDirectPlay && !offer.VideoRequest.ForceTranscoding) return PlaybackMethod.DirectPlay;
        // HLS/转换 URL 的服务器会话按 Transcode 上报，不能根据源编解码器猜测是否只是 remux。
        if ((source.CanTranscode || source.CanDirectStream && !offer.VideoRequest.ForceTranscoding) && !string.IsNullOrWhiteSpace(source.TranscodingUrl)) return PlaybackMethod.Transcode;
        if (source.CanDirectStream && !offer.VideoRequest.ForceTranscoding) return PlaybackMethod.DirectStream;
        throw new NotSupportedException("服务器没有返回允许的播放路径。");
    }

    /// <summary>解析协商允许的实际地址；原文件/STRM 复用原路径，转换只接受当前服务器 API 范围。</summary>
    /// <param name="offer">固定播放会话。</param>
    /// <param name="source">用户已明确选择的版本。</param>
    /// <param name="audioOnly">音频条目为 true。</param>
    /// <param name="cancellationToken">起播取消信号。</param>
    /// <returns>仅供播放器内存使用的含凭据 URI，禁止写日志；取流才创建编码。</returns>
    public Task<Uri> ResolvePlaybackStreamAsync(PlaybackOffer offer, PlaybackSource source, bool audioOnly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var method = GetPlaybackMethod(offer, source);
        if (method == PlaybackMethod.DirectPlay) return ResolveDirectStreamAsync(offer, source, audioOnly, cancellationToken);
        if (offer.CompatibleAudio) return Task.FromResult(GetCompatibleAudioStreamUri(offer, source));
        var path = source.TranscodingUrl;
        if (method == PlaybackMethod.DirectStream)
            path = $"{(audioOnly ? "Audio" : "Videos")}/{Segment(offer.ItemId)}/stream?Static=false";
        var uri = ResolveServerDeliveryUri(path!);
        var builder = new UriBuilder(uri);
        var query = System.Web.HttpUtility.ParseQueryString(builder.Query);
        // 会话与版本不允许被服务端 URL 中的其他身份覆盖；缺省时补齐固定值。
        foreach (var pair in new Dictionary<string, string> { ["MediaSourceId"] = source.Id, ["PlaySessionId"] = offer.PlaySessionId, ["DeviceId"] = DeviceId })
        {
            if (query[pair.Key] is { } existing && existing != pair.Value)
                throw new InvalidDataException("转换地址与当前播放身份不一致。");
            query[pair.Key] = pair.Value;
        }
        foreach (var pair in new Dictionary<string, int?> { ["AudioStreamIndex"] = offer.TrackSelection?.AudioIndex, ["SubtitleStreamIndex"] = offer.TrackSelection?.SubtitleIndex })
        {
            if (pair.Value is not { } index) continue;
            var value = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (query[pair.Key] is { } existing && existing != value) throw new InvalidDataException("转换地址没有采用请求的轨道。");
            query[pair.Key] = value;
        }
        query.Remove("api_key");
        query.Remove("ApiKey");
        query[TokenQueryParameter] = _token ?? throw new InvalidOperationException("播放需要认证。");
        builder.Query = query.ToString();
        return Task.FromResult(builder.Uri);
    }

    /// <summary>服务器返回的根相对 API 路径保留反代前缀；已有前缀不重复拼接，绝对地址必须属于当前 API 根。</summary>
    private Uri ResolveServerDeliveryUri(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("//") || path.Contains('\\')) throw new InvalidDataException("转换地址无效。");
        Uri uri;
        if (path.StartsWith(BaseUri.AbsolutePath, StringComparison.Ordinal)) uri = new Uri(BaseUri, path);
        else uri = new Uri(BaseUri, path.TrimStart('/'));
        if (uri.Scheme != BaseUri.Scheme || uri.Authority != BaseUri.Authority || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 ||
            !uri.AbsolutePath.StartsWith(BaseUri.AbsolutePath, StringComparison.Ordinal))
            throw new InvalidDataException("转换地址不属于当前服务器 API。");
        return uri;
    }
}
