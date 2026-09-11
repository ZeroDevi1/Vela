namespace Vela.Domain;

/// <summary>服务端协商的可选媒体版本，不包含凭据和本地文件路径。</summary>
/// <param name="Id">服务端媒体源 ID。</param>
/// <param name="Name">供用户选择的版本名称。</param>
/// <param name="CanDirectPlay">服务端是否允许直接播放该版本。</param>
/// <param name="RequiresOpening">是否需另行打开直播流；当前常规视频流程不自动打开。</param>
/// <param name="UseOriginalFile">单版本本地原文件使用 Download 端点保留轨道、字体及 PTS；云盘与多版本使用 stream。</param>
/// <param name="IsStrm">是否为 URL 容器，需要读取源地址而不是把文本当作视频。</param>
/// <param name="RemoteUri">服务器提供的 HTTP(S) 媒体地址；可含远程凭据，只在内存使用，不得记录。</param>
public sealed record PlaybackSource(string Id, string Name, bool CanDirectPlay, bool RequiresOpening,
    bool UseOriginalFile = false, bool IsStrm = false, Uri? RemoteUri = null)
{
    /// <summary>服务端在本次能力协商中允许转码该版本；实际端点仍可能因权限或编码器失败而报错。</summary>
    public bool CanTranscode { get; init; }
    /// <summary>服务器给出的转码或直放不兼容原因代码；缺失为空，不推测为特定原因，不改变播放许可。</summary>
    public IReadOnlyList<string> TranscodeReasons { get; init; } = [];
    /// <summary>该版本需要独立加载的外部文字字幕；身份只在本版本内有效。</summary>
    public IReadOnlyList<PlaybackSubtitle> ExternalSubtitles { get; init; } = [];

    /// <summary>只返回显示名，避免默认 record 输出泄露远程媒体 URL。</summary>
    /// <returns>媒体版本显示名，不含地址。</returns>
    public override string ToString() => Name;
}

/// <summary>一次固定条目的播放协商结果。</summary>
/// <param name="ItemId">所属媒体条目 ID。</param>
/// <param name="PlaySessionId">服务端播放会话 ID，用于固定后续上报身份。</param>
/// <param name="Sources">全部媒体版本，不能静默选择同名的另一个版本。</param>
public sealed record PlaybackOffer(string ItemId, string PlaySessionId, IReadOnlyList<PlaybackSource> Sources)
{
    /// <summary>本次明确请求音频 MP3 转码；取流与上报共用此标志，不能用于视频。</summary>
    public bool CompatibleAudio { get; init; }
}

/// <summary>当前版本的外部文字字幕；交付地址可能含凭据，只保存在会话内存。</summary>
/// <param name="Index">服务器轨道索引，非负，不等同于 MPV sid。</param>
/// <param name="Name">字幕显示名称。</param>
/// <param name="Codec">服务器报告的文字编码。</param>
/// <param name="DeliveryUrl">服务器提供的交付地址，可为相对路径；缺失时使用协议端点。</param>
public sealed record PlaybackSubtitle(int Index, string Name, string Codec, string? DeliveryUrl)
{
    /// <summary>只输出显示名，防止默认 record 字符串泄露交付地址。</summary>
    /// <returns>字幕显示名。</returns>
    public override string ToString() => Name;
}
