using System.ComponentModel;
using Microsoft.UI.Xaml;
using Vela.Core;

namespace Vela.Player;

public enum PlaybackStatusKind { Idle, Loading, Playing, Paused, Buffering, Ended, Failed }

/// <summary>内核播放状态。</summary>
/// <param name="Error"><see cref="PlaybackStatusKind.Failed"/> 时的用户可读原因；其余状态为 null。</param>
public readonly record struct PlaybackStatus(PlaybackStatusKind Kind, string? Error = null)
{
    public static PlaybackStatus Idle => new(PlaybackStatusKind.Idle);
    public static PlaybackStatus Failed(string error) => new(PlaybackStatusKind.Failed, error);
    public static implicit operator PlaybackStatus(PlaybackStatusKind kind) => new(kind);
}

/// <summary>画面比例：适应（留黑边）、填充（裁切）、拉伸（不保持比例）。</summary>
public enum VideoGravity { Fit, Fill, Stretch }

public static class VideoGravityExtensions
{
    public static string Title(this VideoGravity gravity) => gravity switch
    {
        VideoGravity.Fit => "适应",
        VideoGravity.Fill => "填充",
        VideoGravity.Stretch => "拉伸",
        _ => throw new ArgumentOutOfRangeException(nameof(gravity))
    };
}

/// <summary>画面的显示变换。</summary>
/// <param name="QuarterTurns">顺时针旋转的 90° 次数，0...3。</param>
/// <param name="Zoom">缩放倍率，1 为原始大小。</param>
/// <param name="PanX">缩放后的平移量，以画面宽度为 1 的比例（正值向右）。</param>
/// <param name="PanY">以画面高度为 1 的比例（正值向下）。</param>
public readonly record struct VideoTransform(VideoGravity Gravity = VideoGravity.Fit, int QuarterTurns = 0, double Zoom = 1, double PanX = 0, double PanY = 0);

/// <summary>交给内核的播放请求，已与服务器无关。</summary>
public sealed record PlaybackSource
{
    public required Uri Url { get; init; }
    public required string Title { get; init; }
    public string? Subtitle { get; init; }
    /// <summary>起播位置（影片位置，秒）；断点续播时使用。</summary>
    public double StartTime { get; init; }
    /// <summary>部分直链需要的额外请求头。系统内核只对 HLS 生效，优先使用 URL 鉴权。</summary>
    public IReadOnlyDictionary<string, string> HttpHeaders { get; init; } = new Dictionary<string, string>();
    /// <summary>前向缓冲时长（秒）；0 表示交给内核决定。</summary>
    public int ForwardBufferSeconds { get; init; }
    /// <summary>片源估算码率（bit/s），用于弱网自适应防锯齿蓄水缓冲策略；未知时为 null。</summary>
    public int? Bitrate { get; init; }
    /// <summary>服务端元数据给出的预期总时长（秒）；用于识别流提前 EOF，未知时为 0。</summary>
    public double ExpectedDuration { get; init; }
    /// <summary>识别出的 VR 排布；不是 VR 片源时为 null。非 null 且内核支持时，起播即开启「VR 转平面」。</summary>
    public VRLayout? VrLayout { get; init; }
    /// <summary>
    /// 裁剪后的 HLS 媒体列表文本（地址均为绝对地址）；非 null 时内核播放它而不是 <see cref="Url"/> 指向的列表。
    /// 与 <see cref="TimeOffset"/> 配套：列表只含影片某一位置之后的分片。
    /// </summary>
    public string? HlsPlaylist { get; init; }
    /// <summary>
    /// 媒体自身时间轴的 0 点在影片中的位置（秒）。内核对外报告的位置 / 时长 / 缓冲与接受的定位目标都是影片位置，内部换算。
    /// 定位到早于它的位置做不到，调用方应重新选流。
    /// </summary>
    public double TimeOffset { get; init; }
    /// <summary>起播时选中的内嵌音轨（同类轨道内的序号，从 0 开始）；null 用媒体自身的默认音轨。只有直放原文件的内核使用。</summary>
    public int? AudioOrdinal { get; init; }
    /// <summary>起播时选中的内嵌字幕轨序号；null 为不显示（除非 <see cref="UsesDefaultSubtitle"/>）。只有自己渲染字幕的内核使用。</summary>
    public int? SubtitleOrdinal { get; init; }
    /// <summary>没有指定字幕轨时按媒体自身的默认 / 强制标记显示字幕（播放外部地址时使用）。</summary>
    public bool UsesDefaultSubtitle { get; init; }
}

/// <summary>
/// 可替换的播放内核。界面与手势只依赖此接口；mpv 为主内核，系统内核（Windows.Media.Playback）在用户选择「系统」或片源受 mpv 限制时使用。
/// 所有成员只能在创建它的 UI 线程访问；状态属性变化经 <see cref="INotifyPropertyChanged"/> 通知（约每 250 ms 刷新一次）。
/// </summary>
public interface IPlaybackEngine : INotifyPropertyChanged
{
    PlaybackEngineKind Kind { get; }
    PlaybackStatus Status { get; }
    /// <summary>当前位置（秒）。</summary>
    double CurrentTime { get; }
    /// <summary>总时长（秒）；直播或未知时为 0。</summary>
    double Duration { get; }
    /// <summary>已缓冲到的位置（秒）。</summary>
    double BufferedTime { get; }
    double Rate { get; }
    /// <summary>最近测得的下载速度（bit/s）；未知时为 null。</summary>
    double? NetworkThroughput { get; }
    /// <summary>是否静音。静音只关闭输出；在 <see cref="Load"/> 之前设置也会在起播后生效。</summary>
    bool IsMuted { get; }
    /// <summary>应用内音量，0...1（不改系统音量）。</summary>
    double Volume { get; }
    /// <summary>视频画面的显示尺寸（已应用像素宽高比）；未知或纯音频时为 (0, 0)。</summary>
    (int Width, int Height) VideoSize { get; }
    /// <summary>直接从内核读取的当前位置（秒），不经过 250 ms 的刷新；用于字幕等需要帧级同步的场景。</summary>
    double PreciseCurrentTime { get; }
    /// <summary>正在跳转或跳转预缓冲中的目标位置（秒）；未处于跳转中时为 null。用于防止进度条回弹并支持快速连跳累加。</summary>
    double? PendingSeekPosition => null;
    /// <summary>是否处于跨缓存区跳转后的主动预缓冲蓄水阶段。</summary>
    bool IsPrebufferingSeek => false;
    /// <summary>跳转预缓冲跑道的填充进度（0...1）。</summary>
    double SeekPrebufferProgress => 0;
    /// <summary>视频画面元素，由播放页放进可视树；随内核实例存活。</summary>
    FrameworkElement Surface { get; }
    /// <summary>精准定位：跳到确切的帧（较慢）；false 时跳到附近关键帧。</summary>
    bool PreciseSeeking { get; set; }
    /// <summary>跳转前预缓冲切换：true 时跨缓存跳转先预缓冲再切换；false 时立即跳转。</summary>
    bool PrebufferSeeking { get => false; set { } }

    /// <summary>当前实际渲染帧率；未知时为 null。按需读取。</summary>
    double? CurrentFrameRate();
    /// <summary>「播放信息」显示的内核诊断项（解码器、输出格式等），键为显示名；不含地址与凭据。</summary>
    IReadOnlyList<(string Name, string Value)> Diagnostics();

    /// <summary>开始加载并自动播放；失败经 <see cref="Status"/> 报告，不抛出。</summary>
    void Load(PlaybackSource source);
    void Play();
    void Pause();
    void Seek(double seconds);
    void SetRate(double rate);
    void SetMuted(bool muted);
    void SetVolume(double volume);
    void SetTransform(VideoTransform transform);
    /// <summary>
    /// 在当前媒体内切换音轨（按音轨出现顺序，从 0 开始）。
    /// 媒体内没有该音轨（如服务器转码后只剩一条）时返回 false，调用方应改为请求服务器重新选流。
    /// </summary>
    bool SelectAudioTrack(int ordinal);
    /// <summary>把当前画面（不含字幕与界面）保存为图片；扩展名决定格式（.jpg / .png）。</summary>
    /// <param name="jpegQuality">0.1...1，仅 JPEG 使用。</param>
    /// <returns>内核无法提供画面（未起播、纯音频、内核不支持）或写入失败时为 false。</returns>
    Task<bool> CaptureFrameAsync(string path, double jpegQuality);
    /// <summary>释放解码与网络资源。调用后实例不再可用。</summary>
    void Stop();
}

/// <summary>
/// 自己解码并渲染字幕的内核（mpv：libass 渲染文本字幕与 PGS 等图形字幕）。
/// 不实现此接口的内核由应用按 WebVTT 绘制文本字幕，图形字幕交给服务器烧录。
/// </summary>
public interface ISubtitleRendering : IPlaybackEngine
{
    /// <summary>当前是否显示着字幕。</summary>
    bool HasSubtitle { get; }
    /// <summary>字幕延迟（秒）：正值字幕晚出现。</summary>
    double SubtitleDelay { get; set; }
    /// <summary>按内嵌字幕轨出现顺序（从 0 开始）选择；null 关闭字幕。媒体内没有该轨时返回 false。</summary>
    bool SelectEmbeddedSubtitle(int? ordinal);
    /// <summary>加载并选中外挂字幕（服务器的字幕地址或本地文件）；失败返回 false。</summary>
    bool LoadExternalSubtitle(Uri url, string? title, string? language);
    /// <summary>应用字幕样式偏好。</summary>
    /// <param name="scale">字号倍率。</param>
    /// <param name="bottomOffset">距画面底部的额外距离，以画面高度为 100 的比例。</param>
    void SetSubtitleStyle(double scale, double bottomOffset);
}

/// <summary>能把 VR 画面（180 / 360 / 鱼眼）按视角反投影成平面的内核。</summary>
public interface IVrFlattening : IPlaybackEngine
{
    /// <summary>开启、更新或关闭「VR 转平面」。可在加载前调用，设置随后续加载保留。</summary>
    /// <param name="layout">片源排布；null 关闭转平面，恢复原画面。</param>
    /// <param name="view">视角；<paramref name="layout"/> 为 null 时忽略。</param>
    void SetVrFlatten(VRLayout? layout, VRViewState view);
}

/// <summary>能对画面做亮度增益的内核（「播放器独立亮度」：只改画面，不改显示器亮度）。</summary>
public interface IBrightnessAdjustable : IPlaybackEngine
{
    /// <param name="level">0...1，0.5 为不调整。</param>
    void SetBrightness(double level);
}

/// <summary>能报告「有声无画」等视频解码问题的内核，播放页据此提示换内核或服务器转码。</summary>
public interface IVideoDecodeDiagnosing : IPlaybackEngine
{
    /// <summary>解码问题的用户可读说明；正常时为 null。</summary>
    string? VideoDecodeIssue { get; }
}
