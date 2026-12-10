using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;

namespace Vela.Player;

/// <summary>
/// 系统内核（Windows.Media.Playback）：播放服务器转码 / 转封装的 HLS 与系统能直接打开的 MP4。
/// 不读取内嵌字幕（文本字幕由应用按 WebVTT 绘制，图形字幕交给服务器烧录），暂不支持截图。
/// 生命周期：构造即创建播放器与画面元素；<see cref="Stop"/> 后不可再用。只能在创建它的 UI 线程访问。
/// </summary>
public sealed class MediaPlayerEngine : ObservableObject, IPlaybackEngine
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    private readonly MediaPlayer _player = new() { AutoPlay = true };
    private readonly MediaPlayerElement _element = new()
    {
        AreTransportControlsEnabled = false, Stretch = Stretch.Uniform, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
        IsTabStop = false
    };
    private readonly CompositeTransform _renderTransform = new();
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherQueueTimer _timer;
    /// <summary>每次 <see cref="Load"/> 递增；异步打开与播放器事件据此丢弃属于旧媒体的结果。</summary>
    private int _generation;
    private MediaPlaybackItem? _item;
    /// <summary>HLS 的自适应源，用于读取下载速度；渐进式文件为 null。</summary>
    private AdaptiveMediaSource? _adaptive;
    private string? _failure;
    /// <summary>最近一次 HLS 清单 / 分片下载失败的摘要（资源类型与状态码），供「播放信息」诊断；没有失败时为 null。</summary>
    private string? _lastDownloadFailure;
    /// <summary>当前媒体已成功下载的清单 / 分片个数。</summary>
    private int _completedDownloads;
    /// <summary>媒体打开后要跳到的起播位置（秒）；0 为从头。</summary>
    private double _pendingStart;
    /// <summary>当前媒体时间轴 0 点对应的影片位置（秒），见 <see cref="PlaybackSource.TimeOffset"/>。</summary>
    private double _offset;
    private bool _ended;
    private bool _stopped;
    private VideoTransform _transform = new();

    public MediaPlayerEngine()
    {
        // 系统媒体控制由应用统一管理（两个内核行为一致），不用播放器自带的集成。
        _player.CommandManager.IsEnabled = false;
        _element.RenderTransform = _renderTransform;
        _element.SetMediaPlayer(_player);
        // 仅在存在画面平移时随尺寸更新像素偏移，常规窗口缩放跳过冗余变换更新。
        _element.SizeChanged += (_, _) =>
        {
            if (_transform.PanX != 0 || _transform.PanY != 0) ApplyTransform();
        };
        _player.MediaFailed += (_, args) =>
        {
            var generation = _generation;
            var message = Describe(args.Error);
            _dispatcher.TryEnqueue(() =>
            {
                if (_stopped || generation != _generation) return;
                _failure = message;
                Poll();
            });
        };
        _player.MediaOpened += (_, _) =>
        {
            var generation = _generation;
            _dispatcher.TryEnqueue(() =>
            {
                if (_stopped || generation != _generation) return;
                if (_pendingStart > 0) _player.PlaybackSession.Position = TimeSpan.FromSeconds(_pendingStart);
                _pendingStart = 0;
                Poll();
            });
        };
        _player.MediaEnded += (_, _) =>
        {
            var generation = _generation;
            _dispatcher.TryEnqueue(() =>
            {
                if (_stopped || generation != _generation) return;
                _ended = true;
                Poll();
            });
        };
        _timer = _dispatcher.CreateTimer();
        _timer.Interval = PollInterval;
        _timer.Tick += (_, _) => Poll();
    }

    public PlaybackEngineKind Kind => PlaybackEngineKind.System;
    public FrameworkElement Surface => _element;
    /// <summary>系统内核的定位总是精确到帧，此设置不起作用。</summary>
    public bool PreciseSeeking { get; set; }

    public PlaybackStatus Status { get; private set => SetProperty(ref field, value); } = PlaybackStatus.Idle;
    public double CurrentTime { get; private set => SetProperty(ref field, value); }
    public double Duration { get; private set => SetProperty(ref field, value); }
    public double BufferedTime { get; private set => SetProperty(ref field, value); }
    public double Rate { get; private set => SetProperty(ref field, value); } = 1;
    public double? NetworkThroughput { get; private set => SetProperty(ref field, value); }
    public bool IsMuted { get; private set => SetProperty(ref field, value); }
    public double Volume { get; private set => SetProperty(ref field, value); } = 1;
    public (int Width, int Height) VideoSize { get; private set => SetProperty(ref field, value); }

    public double PreciseCurrentTime => _stopped ? CurrentTime : _player.PlaybackSession.Position.TotalSeconds + _offset;

    public double? CurrentFrameRate()
    {
        if (_stopped || _item is null || _item.VideoTracks.Count == 0) return null;
        var rate = _item.VideoTracks[0].GetEncodingProperties().FrameRate;
        return rate.Denominator > 0 ? (double)rate.Numerator / rate.Denominator : null;
    }

    public IReadOnlyList<(string Name, string Value)> Diagnostics()
    {
        if (_stopped || _item is null) return [];
        var items = new List<(string, string)>();
        if (_item.VideoTracks.Count > 0)
        {
            var video = _item.VideoTracks[0].GetEncodingProperties();
            items.Add(("视频编码", video.Subtype));
            items.Add(("解码分辨率", $"{video.Width}×{video.Height}"));
        }
        if (_item.AudioTracks.Count > 0)
        {
            var audio = _item.AudioTracks[Math.Max(0, _item.AudioTracks.SelectedIndex)].GetEncodingProperties();
            items.Add(("音频编码", audio.Subtype));
            items.Add(("音频声道", audio.ChannelCount.ToString()));
        }
        if (_adaptive is not null) items.Add(("已下载分片", _completedDownloads.ToString()));
        if (_lastDownloadFailure is not null) items.Add(("下载失败", _lastDownloadFailure));
        if (_adaptive is not null) items.Add(("当前码率", $"{_adaptive.CurrentPlaybackBitrate / 1_000_000.0:0.0} Mbps"));
        return items;
    }

    public void Load(PlaybackSource source)
    {
        if (_stopped) return;
        var generation = ++_generation;
        _failure = null;
        _ended = false;
        _offset = source.TimeOffset;
        _lastDownloadFailure = null;
        _completedDownloads = 0;
        CurrentTime = source.StartTime;
        Duration = 0;
        BufferedTime = 0;
        Status = PlaybackStatusKind.Loading;
        _timer.Start();
        _ = OpenAsync(source, generation);
    }

    /// <summary>打开媒体：HLS 走自适应源（可带请求头、可读下载速度），其余交给系统按地址打开。</summary>
    private async Task OpenAsync(PlaybackSource source, int generation)
    {
        MediaSource media;
        AdaptiveMediaSource? adaptive = null;
        try
        {
            if (source.HlsPlaylist is not null || source.Url.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                var client = new Windows.Web.Http.HttpClient();
                foreach (var header in source.HttpHeaders) client.DefaultRequestHeaders.TryAppendWithoutValidation(header.Key, header.Value);
                AdaptiveMediaSourceCreationResult created;
                if (source.HlsPlaylist is { } playlist)
                {
                    // 裁剪后的列表直接从内存给出；列表里的地址都是绝对地址，Url 只作基地址。
                    var content = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                    await content.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(System.Text.Encoding.UTF8.GetBytes(playlist)));
                    content.Seek(0);
                    created = await AdaptiveMediaSource.CreateFromStreamAsync(content, source.Url, "application/vnd.apple.mpegurl", client);
                }
                else
                {
                    created = await AdaptiveMediaSource.CreateFromUriAsync(source.Url, client);
                }
                if (created.Status == AdaptiveMediaSourceCreationStatus.Success) adaptive = created.MediaSource;
                if (adaptive is not null)
                {
                    adaptive.DownloadFailed += (_, args) =>
                    {
                        // 只记录资源类型与状态码，不记录地址（带 token）。
                        var summary = $"{args.ResourceType}：{(args.HttpResponseMessage is { } response ? ((int)response.StatusCode).ToString() : args.ExtendedError?.Message ?? "未知错误")}";
                        _dispatcher.TryEnqueue(() => _lastDownloadFailure = summary);
                    };
                    adaptive.DownloadCompleted += (_, _) => _dispatcher.TryEnqueue(() => _completedDownloads++);
                }
            }
            // 自适应源创建失败（清单不合规等）时仍尝试让系统按地址直接打开。
            media = adaptive is not null ? MediaSource.CreateFromAdaptiveMediaSource(adaptive) : MediaSource.CreateFromUri(source.Url);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (_stopped || generation != _generation) return;
            _failure = "无法打开媒体：" + error.Message;
            Poll();
            return;
        }
        if (_stopped || generation != _generation)
        {
            media.Dispose();
            return;
        }
        var previous = _item;
        _adaptive = adaptive;
        // 不用带起始时间的 MediaPlaybackItem 构造：那样位置与时长都会变成相对起点的值，与服务器时间轴不一致。
        _item = new MediaPlaybackItem(media);
        _pendingStart = Math.Max(0, source.StartTime - _offset);
        _player.Source = _item;
        _player.Play();
        previous?.Source.Dispose();
    }

    public void Play()
    {
        if (_stopped) return;
        if (_ended)
        {
            _ended = false;
            _player.PlaybackSession.Position = TimeSpan.Zero;
        }
        _player.Play();
        Poll();
    }

    public void Pause()
    {
        if (_stopped) return;
        _player.Pause();
        Poll();
    }

    public void Seek(double seconds)
    {
        if (_stopped || _item is null) return;
        var target = Math.Max(_offset, Duration > 0 ? Math.Min(seconds, Duration) : seconds);
        _ended = false;
        _player.PlaybackSession.Position = TimeSpan.FromSeconds(target - _offset);
        CurrentTime = target;
    }

    public void SetRate(double rate)
    {
        if (_stopped) return;
        _player.PlaybackSession.PlaybackRate = rate;
        Rate = rate;
    }

    public void SetMuted(bool muted)
    {
        if (_stopped) return;
        _player.IsMuted = muted;
        IsMuted = muted;
    }

    public void SetVolume(double volume)
    {
        if (_stopped) return;
        _player.Volume = Math.Clamp(volume, 0, 1);
        Volume = _player.Volume;
    }

    public void SetTransform(VideoTransform transform)
    {
        _transform = transform;
        ApplyTransform();
    }

    /// <summary>旋转 90° / 270° 时画面仍按未旋转的尺寸适应窗口（不重新适配），与 mpv 内核不同。</summary>
    private void ApplyTransform()
    {
        if (_stopped) return;
        var stretch = _transform.Gravity switch
        {
            VideoGravity.Fill => Stretch.UniformToFill,
            VideoGravity.Stretch => Stretch.Fill,
            _ => Stretch.Uniform
        };
        if (_element.Stretch != stretch) _element.Stretch = stretch;
        var rotation = _transform.QuarterTurns % 4 * 90;
        if (_renderTransform.Rotation != rotation) _renderTransform.Rotation = rotation;
        if (_renderTransform.ScaleX != _transform.Zoom) _renderTransform.ScaleX = _transform.Zoom;
        if (_renderTransform.ScaleY != _transform.Zoom) _renderTransform.ScaleY = _transform.Zoom;
        var tx = _transform.PanX * _element.ActualWidth;
        var ty = _transform.PanY * _element.ActualHeight;
        if (Math.Abs(_renderTransform.TranslateX - tx) > 0.1) _renderTransform.TranslateX = tx;
        if (Math.Abs(_renderTransform.TranslateY - ty) > 0.1) _renderTransform.TranslateY = ty;
    }

    public bool SelectAudioTrack(int ordinal)
    {
        if (_stopped || _item is null || ordinal < 0 || ordinal >= _item.AudioTracks.Count) return false;
        _item.AudioTracks.SelectedIndex = ordinal;
        return true;
    }

    /// <summary>系统内核不提供解码画面，始终返回 false。</summary>
    public Task<bool> CaptureFrameAsync(string path, double jpegQuality) => Task.FromResult(false);

    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        _generation++;
        _timer.Stop();
        _element.SetMediaPlayer(null);
        _player.Source = null;
        _item?.Source.Dispose();
        _item = null;
        _adaptive = null;
        _player.Dispose();
        Status = PlaybackStatus.Idle;
    }

    private void Poll()
    {
        if (_stopped) return;
        if (_failure is not null)
        {
            Status = PlaybackStatus.Failed(_failure);
            return;
        }
        var session = _player.PlaybackSession;
        if (_item is null || session.PlaybackState is MediaPlaybackState.None or MediaPlaybackState.Opening)
        {
            Status = PlaybackStatusKind.Loading;
            return;
        }
        var position = session.Position.TotalSeconds;
        CurrentTime = position + _offset;
        // 直播等未知时长报告为极大值。
        var duration = session.NaturalDuration.TotalSeconds;
        Duration = duration is > 0 and < 1e7 ? duration + _offset : 0;
        var buffered = position;
        foreach (var range in session.GetBufferedRanges())
        {
            if (range.Start.TotalSeconds <= position + 1 && range.End.TotalSeconds > buffered) buffered = range.End.TotalSeconds;
        }
        BufferedTime = buffered + _offset;
        Rate = session.PlaybackRate;
        VideoSize = ((int)session.NaturalVideoWidth, (int)session.NaturalVideoHeight);
        NetworkThroughput = _adaptive is { InboundBitsPerSecond: > 0 } adaptive ? adaptive.InboundBitsPerSecond : null;
        Status = _ended ? PlaybackStatusKind.Ended : session.PlaybackState switch
        {
            MediaPlaybackState.Buffering => PlaybackStatusKind.Buffering,
            MediaPlaybackState.Paused => PlaybackStatusKind.Paused,
            _ => PlaybackStatusKind.Playing
        };
    }

    private static string Describe(MediaPlayerError error) => error switch
    {
        MediaPlayerError.NetworkError => "网络错误，无法读取媒体",
        MediaPlayerError.DecodingError => "解码失败：系统不支持该媒体的编码",
        MediaPlayerError.SourceNotSupported => "系统内核无法打开该媒体（格式不受支持或地址已失效）",
        MediaPlayerError.Aborted => "播放被中止",
        _ => "播放失败"
    };
}
