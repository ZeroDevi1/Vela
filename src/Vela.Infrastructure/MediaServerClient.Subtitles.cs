using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>为明确选中的外部文字字幕构建交付地址；凭据只附加到固定服务器同源请求。</summary>
    /// <param name="offer">当前客户端协商的播放会话。</param>
    /// <param name="source">属于 offer 的选定版本。</param>
    /// <param name="subtitle">属于该版本的外部文字字幕，不允许跨版本借用。</param>
    /// <returns>仅交给播放器的 HTTP(S) 地址；无效身份、协议或路径失败，绝不记录返回值。</returns>
    public Uri GetSubtitleUri(PlaybackOffer offer, PlaybackSource source, PlaybackSubtitle subtitle)
    {
        if (!offer.Sources.Contains(source) || !source.ExternalSubtitles.Contains(subtitle) || subtitle.Index < 0)
            throw new ArgumentException("字幕不属于当前版本。");
        var extension = subtitle.Codec.ToLowerInvariant() switch
        {
            "ass" => "ass", "ssa" => "ssa", "vtt" or "webvtt" => "vtt",
            "srt" or "subrip" => Kind == ServerKind.Emby ? "vtt" : "srt",
            _ => throw new NotSupportedException("此字幕不是可独立加载的文字格式。")
        };
        // 优先使用服务器明确返回的交付契约；缺失时按协议构建带零起点的字幕端点。
        var sourceId = Kind == ServerKind.Emby && !source.Id.StartsWith("mediasource", StringComparison.Ordinal)
            ? "mediasource_" + source.Id : source.Id;
        var path = subtitle.DeliveryUrl ?? $"Videos/{Segment(offer.ItemId)}/{Segment(sourceId)}/Subtitles/{subtitle.Index}/0/Stream.{extension}";
        if (!Uri.TryCreate(BaseUri, path, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0)
            throw new InvalidDataException("字幕交付地址无效。");
        // 外部交付源只能使用它自身的 URL 凭据，不转发媒体服务器令牌或固定认证头。
        if (uri.Scheme != BaseUri.Scheme || uri.Authority != BaseUri.Authority) return uri;
        uri = ResolveServerDeliveryUri(path);
        var token = _token ?? throw new InvalidOperationException("字幕请求需要认证。");
        var builder = new UriBuilder(uri);
        var query = System.Web.HttpUtility.ParseQueryString(builder.Query);
        // 清掉交付地址中的另一种协议参数，避免旧凭据与当前身份并存。
        query.Remove("api_key");
        query.Remove("ApiKey");
        query[TokenQueryParameter] = token;
        builder.Query = query.ToString();
        return builder.Uri;
    }
}
