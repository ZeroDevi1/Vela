using System.Globalization;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>读取明确条目的下载许可与全部版本，不创建播放或编码会话，不读取媒体文件。</summary>
    public async Task<MediaDownloadOptions> GetDownloadOptionsAsync(string userId, string itemId, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId); ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        if (_token is null) throw new InvalidOperationException("下载需要已认证账号。");
        using var json = await SendAsync(HttpMethod.Get,
            $"Users/{Segment(userId)}/Items/{Segment(itemId)}?{Query(new() { ["Fields"] = MetadataFields + ",CanDownload" })}", null, token);
        var root = json.RootElement;
        if (Required(root, "Id") != itemId) throw new InvalidDataException("下载详情返回了其他条目。");
        var item = ReadItem(root);
        var versions = Elements(root, "MediaSources").Select(source => new MediaDownloadVersion(ReadVersion(source),
            Boolean(source, "RequiresOpening") == true, Boolean(source, "IsInfiniteStream") == true,
            Text(source, "Protocol").Equals("File", StringComparison.OrdinalIgnoreCase) && !IsStrm(source))).ToArray();
        if (versions.GroupBy(x => x.Version.Id).Any(group => group.Count() != 1) ||
            versions.Any(x => x.Version.Size < 0 || x.Version.RunTimeTicks < 0 || x.Version.BitRate < 0 ||
                x.Version.Streams.Any(stream => stream.Index < 0) ||
                x.Version.Streams.Where(stream => stream.Index is not null).GroupBy(stream => stream.Index).Any(group => group.Count() != 1)))
            throw new InvalidDataException("下载版本身份或大小无效。");
        return new(item, Boolean(root, "CanDownload"), Array.AsReadOnly(versions));
    }

    /// <summary>重新验证账号、下载权限与选定版本，准备原文件或 H264/AAC 单文件转换；实际文件请求才启动编码。</summary>
    /// <remarks>返回对象仅限当前客户端生命周期内使用，必须 await using 释放。
    /// 不读取服务器或 STRM 中的外部 URL；取流仍绑定当前 API 根和当前认证头，不写播放进度。</remarks>
    public async Task<MediaDownloadSession> PrepareDownloadAsync(ServerAccount account, MediaDownloadSelection selection, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(account); ArgumentNullException.ThrowIfNull(selection); selection.Validate();
        await ValidateSessionAsync(account, token);
        var options = await GetDownloadOptionsAsync(account.UserId, selection.ItemId, token);
        if (options.CanDownload != true) throw new InvalidOperationException(options.CanDownload == false
            ? "服务器不允许下载此条目。" : "服务器未返回此条目的下载许可。");
        if (options.Item.IsFolder || options.Item.Type is not ("Movie" or "Episode" or "Video" or "MusicVideo" or "Audio" or "AudioBook"))
            throw new NotSupportedException("此条目不是可下载的单个音视频文件。");
        var selected = options.Versions.SingleOrDefault(x => x.Version.Id == selection.MediaSourceId)
            ?? throw new InvalidDataException("所选下载版本已不可用。");
        if (selected.RequiresOpening || selected.IsInfinite) throw new NotSupportedException("直播来源不能作为完整文件下载。");
        var audioOnly = options.Item.Type is "Audio" or "AudioBook";
        if (!selection.IsOriginal && audioOnly) throw new NotSupportedException("音频条目使用原文件下载。");
        var query = new Dictionary<string, string> { ["MediaSourceId"] = selected.Version.Id, ["DeviceId"] = DeviceId };
        string path; string extension; string? encodingSession = null; long? estimate;
        if (selection.IsOriginal)
        {
            // Download 不支持 MediaSourceId；只有确认为条目自身的本地版本才使用它。
            path = selected.IsLocalFile && selected.Version.Id == selection.ItemId
                ? $"Items/{Segment(selection.ItemId)}/Download"
                : $"{(audioOnly ? "Audio" : "Videos")}/{Segment(selection.ItemId)}/stream";
            query["Static"] = "true";
            extension = SafeDownloadExtension(selected.Version.Container);
            estimate = selected.Version.Size;
        }
        else
        {
            var audio = selected.Version.Streams.Where(x => x.Type == "Audio").ToArray();
            if (selection.AudioStreamIndex is { } index && !audio.Any(x => x.Index == index))
                throw new InvalidDataException("所选下载音轨已不可用。");
            using var json = await SendAsync(HttpMethod.Post, $"Items/{Segment(selection.ItemId)}/PlaybackInfo", new
            {
                UserId = account.UserId, DeviceId, IsPlayback = true, AutoOpenLiveStream = false, StartTimeTicks = 0,
                MediaSourceId = selection.MediaSourceId, AudioStreamIndex = selection.AudioStreamIndex, SubtitleStreamIndex = -1,
                MaxStreamingBitrate = checked(selection.VideoBitrate!.Value + 192_000),
                EnableDirectPlay = false, EnableDirectStream = false, EnableTranscoding = true,
                AllowVideoStreamCopy = true, AllowAudioStreamCopy = true,
                DeviceProfile = new
                {
                    Name = "Vela for Windows download", SupportedMediaTypes = "Video",
                    MaxStreamingBitrate = checked(selection.VideoBitrate.Value + 192_000),
                    DirectPlayProfiles = Array.Empty<object>(),
                    TranscodingProfiles = new[] { new { Type = "Video", Container = "mp4", VideoCodec = "h264", AudioCodec = "aac",
                        Protocol = "http", Context = "Streaming", MaxAudioChannels = "2" } }
                }
            }, token);
            var root = json.RootElement;
            if (Text(root, "ErrorCode").Length > 0) throw new InvalidDataException("服务器拒绝下载转换协商。");
            var sources = root.GetProperty("MediaSources").EnumerateArray().ToArray();
            if (sources.GroupBy(x => Required(x, "Id")).Any(group => group.Count() != 1)) throw new InvalidDataException("下载协商版本重复。");
            var source = sources.SingleOrDefault(x => Text(x, "Id") == selection.MediaSourceId);
            if (source.ValueKind != JsonValueKind.Object || Boolean(source, "SupportsTranscoding") != true ||
                Boolean(source, "RequiresOpening") == true || Boolean(source, "IsInfiniteStream") == true)
                throw new InvalidDataException("服务器未允许所选版本进行下载转换。");
            var returnedTracks = Elements(source, "MediaStreams").ToArray();
            if (returnedTracks.Any(x => Integer(x, "Index") < 0) || returnedTracks.Where(x => Integer(x, "Index") is not null)
                .GroupBy(x => Integer(x, "Index")).Any(group => group.Count() != 1)) throw new InvalidDataException("下载协商轨道索引无效或重复。");
            if (selection.AudioStreamIndex is { } chosen && !returnedTracks.Any(x => Text(x, "Type") == "Audio" && Integer(x, "Index") == chosen))
                throw new InvalidDataException("下载协商返回的音轨已变化。");
            encodingSession = Required(root, "PlaySessionId");
            path = $"Videos/{Segment(selection.ItemId)}/stream.mp4"; extension = "mp4";
            query["Static"] = "false"; query["PlaySessionId"] = encodingSession;
            query["VideoCodec"] = "h264"; query["AudioCodec"] = "aac";
            query["VideoBitRate"] = selection.VideoBitrate.Value.ToString(CultureInfo.InvariantCulture);
            query["AudioBitRate"] = "192000"; query["MaxHeight"] = selection.MaxHeight!.Value.ToString(CultureInfo.InvariantCulture);
            query["TranscodingMaxAudioChannels"] = "2"; query["EnableAutoStreamCopy"] = "true";
            query["AllowVideoStreamCopy"] = "true"; query["AllowAudioStreamCopy"] = "true";
            query["BreakOnNonKeyFrames"] = "true"; query["SubtitleStreamIndex"] = "-1";
            if (selection.AudioStreamIndex is { } chosenAudio) query["AudioStreamIndex"] = chosenAudio.ToString(CultureInfo.InvariantCulture);
            var runtime = selected.Version.RunTimeTicks ?? options.Item.RunTimeTicks;
            var bitrate = Math.Min(selection.VideoBitrate.Value, selected.Version.BitRate is > 0 and <= int.MaxValue ? (int)selected.Version.BitRate : selection.VideoBitrate.Value);
            var calculated = runtime is > 0 ? (decimal)runtime.Value / 10_000_000 * (bitrate + 192_000L) / 8 : (decimal?)null;
            estimate = calculated is >= 0 and <= long.MaxValue ? (long)calculated : null;
        }
        var uri = new Uri(BaseUri, path + "?" + Query(query));
        var headers = _http.DefaultRequestHeaders.Select(pair => new KeyValuePair<string, string[]>(pair.Key, pair.Value.ToArray())).ToArray();
        var identity = JsonSerializer.Serialize(new { account.Id, account.ServerId, account.UserId, account.Kind, Selection = selection });
        return new(options.Item, selection, extension, estimate, identity, uri, headers,
            encodingSession is null ? null : async cancellation =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation); timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var request = new HttpRequestMessage(HttpMethod.Delete, "Videos/ActiveEncodings?" + Query(new()
                    { ["DeviceId"] = DeviceId, ["PlaySessionId"] = encodingSession }));
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!response.IsSuccessStatusCode) throw new HttpRequestException("停止下载编码失败。", null, response.StatusCode);
            });
    }

    private static string SafeDownloadExtension(string value)
    {
        var extension = value.Trim().TrimStart('.').ToLowerInvariant();
        return extension.Length is > 0 and <= 12 && extension.All(char.IsAsciiLetterOrDigit) ? extension : "media";
    }
}

/// <summary>只在内存中的下载会话。使用一次 TransferAsync，随后释放；实际请求过转码流时释放会停止该设备/会话编码。</summary>
public sealed class MediaDownloadSession : IAsyncDisposable
{
    private readonly Uri _uri;
    private readonly KeyValuePair<string, string[]>[] _headers;
    private readonly Func<CancellationToken, Task>? _stop;
    private readonly string _identity;
    private int _used, _disposed;
    private bool _requested;
    private Task<string>? _transfer;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    public MediaItem Item { get; }
    public MediaDownloadSelection Selection { get; }
    public string Extension { get; }
    public long? EstimatedBytes { get; }

    internal MediaDownloadSession(MediaItem item, MediaDownloadSelection selection, string extension, long? estimatedBytes,
        string identity, Uri uri, KeyValuePair<string, string[]>[] headers, Func<CancellationToken, Task>? stop)
    { Item = item; Selection = selection; Extension = extension; EstimatedBytes = estimatedBytes; _identity = identity; _uri = uri; _headers = headers; _stop = stop; }

    /// <summary>将当前来源交给传输核心；同一会话只能启动一次。转码不做字节续传，旧分片要求明确重新开始。</summary>
    /// <param name="transfer">可复用的文件传输实例，调用方负责释放。</param>
    /// <param name="directory">此任务独立的绝对目录。</param>
    /// <param name="progress">已刷盘的进度；估算大小不会替代实际响应总量。</param>
    /// <param name="token">暂停或取消信号。</param>
    public Task<string> TransferAsync(DownloadFileTransfer transfer, string directory, Action<DownloadTransferProgress>? progress, CancellationToken token)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (_used != 0) throw new InvalidOperationException("此下载会话已使用，请重新验证并准备来源。");
            _used = 1;
            return _transfer = RunAsync();
        }
        async Task<string> RunAsync()
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            return await transfer.RunAsync(directory, _identity, () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, _uri);
                foreach (var header in _headers) request.Headers.Add(header.Key, header.Value);
                _requested = true; return request;
            }, Selection.IsOriginal, progress, linked.Token);
        }
    }

    /// <summary>取消并等待传输结束后清理编码；传输错误由 TransferAsync 返回，清理错误单独传播。停止只尝试一次。</summary>
    public async ValueTask DisposeAsync()
    {
        Task<string>? running;
        lock (_gate) { if (_disposed != 0) return; _disposed = 1; _lifetime.Cancel(); running = _transfer; }
        try
        {
            if (running is not null) try { await running; } catch { /* 原传输任务仍向调用方传播错误。 */ }
            if (_requested && _stop is not null) await _stop(CancellationToken.None);
        }
        finally { _lifetime.Dispose(); }
    }
    public override string ToString() => Item.Name;
}
