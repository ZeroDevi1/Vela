using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;
using WinRT;

namespace Vela.Player;

/// <summary>保留 libmpv 错误码，供加载失败恢复区分输出/格式错误；不包含媒体地址。</summary>
internal sealed class MpvException(int errorCode, string operation) : InvalidOperationException($"MPV {operation}失败：{errorCode}。")
{
    public int ErrorCode { get; } = errorCode;
}

/// <summary>mpv 事件的必要字段（编号见 libmpv <c>client.h</c> 的 <c>mpv_event_id</c>）。</summary>
/// <param name="EndFileReason"><see cref="EndFile"/> 事件的结束原因：0 播完、2 被停止或替换、3 退出、4 出错、5 重定向。</param>
/// <param name="Error"><see cref="EndFile"/> 且原因为出错时的 mpv 错误码（负数）。</param>
internal readonly record struct MpvEvent(
    int Id,
    int EndFileReason,
    int Error,
    ulong ReplyUserdata = 0,
    int PropertyFormat = 0,
    double DoubleValue = 0,
    bool BoolValue = false,
    string? StringValue = null)
{
    public const int EndFile = 7;
    public const int FileLoaded = 8;
    public const int VideoReconfig = 17;
    public const int Seek = 20;
    public const int PlaybackRestart = 21;
    public const int PropertyChange = 22;
    public const int ReasonError = 4;

    public const int FormatNone = 0;
    public const int FormatString = 1;
    public const int FormatFlag = 3;
    public const int FormatInt64 = 4;
    public const int FormatDouble = 5;
}

/// <summary>客户端 libmpv 会话；调用方串行访问，并在销毁前从 XAML 面板解绑。</summary>
internal sealed class MpvSession : IDisposable
{
    /// <summary>独占原生客户端句柄；零表示已释放。</summary>
    private nint _handle;

    /// <summary>当前会话是否支持按片源开启磁盘解复用缓存。</summary>
    public bool CanCacheOnDisk => DiskCacheDirectory is not null;

    /// <summary>mpv 磁盘缓存目录路径；未启用磁盘缓存时为 null。</summary>
    public string? DiskCacheDirectory { get; }

    /// <summary>创建 D3D11 composition 会话；缺 DLL、选项不支持或初始化失败时抛异常。</summary>
    /// <param name="renderingOptions">可选的可信渲染配置；仅允许固定色彩输出选项，null 沿用默认配置。</param>
    /// <param name="localFilesOnly">离线会话禁用外部引用、自动伴随文件及 FFmpeg 网络协议；调用方仍须只传已校验的本地绝对路径。</param>
    /// <param name="lightweight">轻量模式（如进度条关键帧预览）：关闭异步解码队列、音频与高阶着色器，显著降低延迟与常驻内存。</param>
    /// <param name="hwdecCodecs">可选 GPU 实测硬解编码列表；null 时回退 <c>all</c>。</param>
    public MpvSession(
        IReadOnlyDictionary<string, string>? renderingOptions = null,
        bool localFilesOnly = false,
        bool lightweight = false,
        string? hwdecCodecs = null)
    {
        _handle = Native.Create();
        if (_handle == 0) throw new InvalidOperationException("mpv_create 返回空句柄。");
        try
        {
            // 禁用用户配置、内置脚本、OSD 与终端/键鼠输入子系统，消除无关初始化与逐帧开销（画面效果完全不变）。
            foreach (var option in new Dictionary<string, string>
            {
                ["config"] = "no", ["load-scripts"] = "no", ["ytdl"] = "no",
                ["vo"] = "gpu", ["gpu-api"] = "d3d11", ["gpu-context"] = "d3d11",
                ["d3d11-output-mode"] = "composition", ["d3d11-composition-size"] = lightweight ? "480x270" : "640x360",
                ["hwdec"] = "d3d11va,d3d11va-copy,auto-safe", ["keep-open"] = "yes", ["idle"] = "yes",
                // 沿用源字幕缩放默认值；已保存的用户样式在加载时覆盖，不套用 Android 横竖屏补偿。
                ["sub-scale"] = "1.5"
            })
                Check(Native.SetOption(_handle, option.Key, option.Value), option.Key);

            // 关闭无界面需求的内置组件与日志格式化，减少 libmpv 内部锁与字符串开销。
            TrySetOption("terminal", "no");
            TrySetOption("msg-level", "all=no");
            TrySetOption("osc", "no");
            TrySetOption("osd-bar", "no");
            TrySetOption("osd-level", "0");
            TrySetOption("audio-display", "no");
            TrySetOption("input-default-bindings", "no");
            TrySetOption("input-vo-keyboard", "no");
            TrySetOption("input-cursor", "no");
            TrySetOption("load-auto-profiles", "no");
            TrySetOption("load-stats-overlay", "no");
            TrySetOption("load-console", "no");
            TrySetOption("load-commands", "no");
            TrySetOption("load-select", "no");
            TrySetOption("load-positioning", "no");
            TrySetOption("d3d11-warp", "no");

            if (lightweight)
            {
                // 预览会话只抓关键帧缩略图：跳过音频、字幕与非关键帧解码，关闭多余中间纹理与高阶滤镜。
                TrySetOption("ao", "null");
                TrySetOption("audio", "no");
                TrySetOption("sub", "no");
                // 传入自定义渲染选项（如 gpu-next 杜比视界/HDR 色彩映射）时保留着色器管线。
                if (renderingOptions is null) TrySetOption("gpu-dumb-mode", "yes");
                TrySetOption("vd-lavc-skipframe", "nonkey");
                TrySetOption("demuxer-mkv-probe-start-time", "no");
                TrySetOption("demuxer-mkv-probe-video-duration", "no");
                TrySetOption("demuxer-lavf-probesize", "262144");
                TrySetOption("demuxer-lavf-analyzeduration", "1");
                TrySetOption("network-timeout", "15");
                TrySetOption("stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_on_http_error=4xx,5xx,reconnect_delay_max=4");
                TrySetOption("vd-queue-enable", "no");
                TrySetOption("ad-queue-enable", "no");
                TrySetOption("cache", "no");
                TrySetOption("demuxer-readahead-secs", "0");
                TrySetOption("demuxer-max-bytes", "16MiB");
                TrySetOption("demuxer-max-back-bytes", "0");
            }
            else
            {
                // 零拷贝 D3D11VA + 按 CPU 档位分级的异步解码队列 + 三重缓冲交换链，兼顾高刷/4K 蓝光吞吐与低端机流畅度。
                // 所有增强选项均走 TrySetOption，旧版 libmpv 不支持时静默忽略，不阻塞初始化。
                var isWeakCpu = PlaybackCapabilityProbe.CpuTier == CpuDecodeTier.Weak;
                TrySetOption("hwdec-codecs", string.IsNullOrWhiteSpace(hwdecCodecs) ? "all" : hwdecCodecs);
                TrySetOption("hwdec-extra-frames", isWeakCpu ? "6" : "8");
                TrySetOption("hwdec-software-fallback", "10");
                TrySetOption("vd-lavc-check-hw-profile", "yes");
                TrySetOption("vd-lavc-dr", "yes");
                TrySetOption("vd-lavc-framedrop", "nonref");
                TrySetOption("vd-lavc-threads", "0");
                if (isWeakCpu)
                {
                    TrySetOption("vd-lavc-fast", "yes");
                    TrySetOption("dither-depth", "no");
                    TrySetOption("deband", "no");
                }
                TrySetOption("vd-queue-enable", "yes");
                TrySetOption("vd-queue-max-bytes", isWeakCpu ? "64MiB" : "128MiB");
                TrySetOption("vd-queue-max-samples", isWeakCpu ? "8" : "16");
                TrySetOption("vd-queue-max-secs", "1");
                TrySetOption("ad-queue-enable", "yes");
                TrySetOption("ad-queue-max-bytes", "16MiB");
                TrySetOption("ad-queue-max-samples", "24");
                // D3D11 Composition 三重缓冲与高速缩放着色器：消除高刷屏与 4K HDR 管线气泡。
                TrySetOption("swapchain-depth", "3");
                TrySetOption("allow-delayed-peak-detect", "yes");
                TrySetOption("framedrop", "vo");
                TrySetOption("cscale", "bilinear");
                TrySetOption("dscale", isWeakCpu ? "bilinear" : "mitchell");
                TrySetOption("video-sync", "audio");
                TrySetOption("hr-seek-framedrop", "yes");
                TrySetOption("demuxer-thread", "yes");
                // 跳过远程蓝光 MKV 的尾部时长/起始时间二次探测，大幅压低弱网高 RTT 起播与跳转延迟。
                TrySetOption("demuxer-mkv-probe-start-time", "no");
                TrySetOption("demuxer-mkv-probe-video-duration", "no");
                TrySetOption("demuxer-mkv-subtitle-preroll", "index");
                TrySetOption("demuxer-lavf-probesize", "4MiB");
                TrySetOption("demuxer-lavf-analyzeduration", "5");
                TrySetOption("audio-pitch-correction", "yes");
                TrySetOption("gpu-shader-cache", "yes");
                var shaderCacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "cache", "shaders");
                try
                {
                    Directory.CreateDirectory(shaderCacheDir);
                    TrySetOption("gpu-shader-cache-dir", shaderCacheDir);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            if (localFilesOnly)
            {
                Check(Native.SetOption(_handle, "access-references", "no"), "离线引用限制");
                Check(Native.SetOption(_handle, "autoload-files", "no"), "离线伴随文件限制");
                Check(Native.SetOption(_handle, "demuxer-lavf-o", "protocol_whitelist=file"), "离线协议限制");
            }
            else if (!lightweight)
            {
                // 只有受 MpvEngine 文件大小监控的网络播放才开启磁盘写入。
                var isWeakCpu = PlaybackCapabilityProbe.CpuTier == CpuDecodeTier.Weak;
                TrySetOption("cache", "yes");
                TrySetOption("cache-on-disk", "no");
                var demuxerCacheDir = PrepareDemuxerCacheDirectory();
                if (demuxerCacheDir is not null && TrySetOption("demuxer-cache-dir", demuxerCacheDir))
                    DiskCacheDirectory = demuxerCacheDir;
                TrySetOption("demuxer-seekable-cache", "yes");
                TrySetOption("force-seekable", "yes");
                TrySetOption("stream-buffer-size", isWeakCpu ? "4MiB" : "8MiB");
                TrySetOption("demuxer-lavf-buffersize", isWeakCpu ? "1048576" : "2097152");
                TrySetOption("demuxer-max-bytes", "256MiB");
                TrySetOption("demuxer-max-back-bytes", "64MiB");
                TrySetOption("demuxer-readahead-secs", "600");
                TrySetOption("cache-secs", "600");
                TrySetOption("cache-pause-initial", "yes");
                TrySetOption("cache-pause-wait", "1.5");
                TrySetOption("network-timeout", "30");
            }
            if (renderingOptions is not null)
            {
                // 渲染选项只能覆盖色彩链路，不允许覆盖脚本、认证、网络或窗口隔离配置。
                string[] allowed = ["vo", "target-trc", "target-prim", "d3d11-output-csp", "target-colorspace-hint", "tone-mapping", "hdr-compute-peak", "video-output-levels"];
                foreach (var option in renderingOptions)
                {
                    if (!allowed.Contains(option.Key)) throw new ArgumentException("渲染选项不在允许范围内。", nameof(renderingOptions));
                    Check(Native.SetOption(_handle, option.Key, option.Value), option.Key);
                }
            }
            Check(Native.Initialize(_handle), "初始化");
        }
        catch
        {
            // 初始化中途失败也必须释放已分配的线程和句柄，然后保留原错误。
            Dispose();
            throw;
        }
    }

    /// <summary>提交结构化命令；不经 shell 或命令字符串解析，失败抛异常。</summary>
    /// <param name="arguments">命令名及独立 UTF-8 参数，不允许空数组或空参数。</param>
    public void Command(params string[] arguments) => InvokeCommand(async: false, arguments);

    /// <summary>异步提交结构化命令（<c>mpv_command_async</c>）：立即返回，绝不阻塞 UI 线程（用于 seek / 连跳 / 切流）。</summary>
    public void CommandAsync(params string[] arguments) => InvokeCommand(async: true, arguments);

    private void InvokeCommand(bool async, string[] arguments)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        ArgumentOutOfRangeException.ThrowIfZero(arguments.Length);
        var strings = new nint[arguments.Length];
        var vector = Marshal.AllocHGlobal((arguments.Length + 1) * nint.Size);
        try
        {
            // mpv_command / mpv_command_async 要求以空指针结尾的 UTF-8 指针数组，路径中的引号无需转义。
            for (var index = 0; index < arguments.Length; index++)
            {
                ArgumentNullException.ThrowIfNull(arguments[index]);
                strings[index] = Marshal.StringToCoTaskMemUTF8(arguments[index]);
                Marshal.WriteIntPtr(vector, index * nint.Size, strings[index]);
            }
            Marshal.WriteIntPtr(vector, arguments.Length * nint.Size, 0);
            var code = async ? Native.CommandAsync(_handle, 0, vector) : Native.Command(_handle, vector);
            Check(code, arguments[0]);
        }
        finally
        {
            foreach (var pointer in strings) Marshal.FreeCoTaskMem(pointer);
            Marshal.FreeHGlobal(vector);
        }
    }

    /// <summary>更新合成像素尺寸；调用方将面板 DIP 乘对应 CompositionScale，零尺寸必须先过滤。</summary>
    /// <param name="width">输出宽度，单位物理像素，必须大于零。</param>
    /// <param name="height">输出高度，单位物理像素，必须大于零。</param>
    public void Resize(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Check(Native.SetProperty(_handle, "d3d11-composition-size", $"{width}x{height}"), "调整尺寸");
    }

    /// <summary>读取当前合成指针；尚未创建交换链返回零，其他失败抛异常。指针归 mpv 所有。</summary>
    /// <returns>借用的 IDXGISwapChain 地址；只在本会话存活期间使用。</returns>
    public nint GetSwapChain()
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        var result = Native.GetInt64(_handle, "display-swapchain", 4, out var value);
        if (result == -10) return 0; // MPV_ERROR_PROPERTY_UNAVAILABLE：VO 尚未就绪。
        Check(result, "读取交换链");
        return (nint)value;
    }

    /// <summary>读取播放位置以验证媒体时钟实际推进，而不是只检查 DLL 或交换链。</summary>
    /// <returns>秒数；媒体尚不可读返回 null，其他错误抛异常。</returns>
    public double? GetPosition()
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        var result = Native.GetDouble(_handle, "time-pos", 5, out var value);
        if (result == -10) return null;
        Check(result, "读取播放位置");
        return value;
    }

    /// <summary>读取可诊断属性的原始文本，保留“不适用/尚不可用”与实际错误的区别。</summary>
    /// <param name="name">可信代码指定的 mpv 属性名；不可用于输出媒体 URL 或凭据。</param>
    /// <returns>属性文本；MPV_ERROR_PROPERTY_UNAVAILABLE 返回 null，其余负错误码抛异常。</returns>
    public string? GetText(string name)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        var result = Native.GetString(_handle, name, 1, out var pointer);
        if (result == -10) return null;
        Check(result, $"读取 {name}");
        try
        {
            return Marshal.PtrToStringUTF8(pointer)
                ?? throw new InvalidOperationException($"MPV 属性 {name} 返回空指针。");
        }
        finally { Native.Free(pointer); }
    }

    /// <summary>运行时设置属性或选项（mpv 的选项同时是可写属性）；失败抛 <see cref="MpvException"/>。</summary>
    /// <param name="name">可信代码指定的属性名。</param>
    /// <param name="value">mpv 文本格式的值，如 <c>yes</c>、<c>1.5</c>。</param>
    public void SetProperty(string name, string value)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        Check(Native.SetProperty(_handle, name, value), $"设置 {name}");
    }

    /// <summary>设置属性但不因失败抛出：用于媒体未加载时可能不可用、且失败不影响播放的属性（如字幕样式）。</summary>
    /// <returns>是否设置成功。</returns>
    public bool TrySetProperty(string name, string value) =>
        _handle != 0 && Native.SetProperty(_handle, name, value) >= 0;

    /// <summary>异步设置浮点属性（<c>mpv_set_property_async</c>）：立即返回，不阻塞 UI 线程（用于高频画面缩放 / 平移）。</summary>
    public bool TrySetPropertyDoubleAsync(string name, double value)
    {
        if (_handle == 0 || !double.IsFinite(value)) return false;
        return Native.SetPropertyDoubleAsync(_handle, 0, name, MpvEvent.FormatDouble, ref value) >= 0;
    }

    /// <summary>异步设置布尔属性（<c>mpv_set_property_async</c>）：零字符串分配、不阻塞 UI 线程。</summary>
    public bool TrySetPropertyFlagAsync(string name, bool value)
    {
        if (_handle == 0) return false;
        var flag = value ? 1 : 0;
        return Native.SetPropertyFlagAsync(_handle, 0, name, MpvEvent.FormatFlag, ref flag) >= 0;
    }

    /// <summary>异步设置字符串属性（<c>mpv_set_property_async</c>）：libmpv 立即拷贝字符串后返回，不等待核心锁（用于 VR 动态 uniform 等）。</summary>
    public bool TrySetPropertyStringAsync(string name, string value)
    {
        if (_handle == 0) return false;
        var utf8 = Marshal.StringToCoTaskMemUTF8(value);
        try
        {
            var pointer = utf8;
            return Native.SetPropertyStringAsync(_handle, 0, name, MpvEvent.FormatString, ref pointer) >= 0;
        }
        finally { Marshal.FreeCoTaskMem(utf8); }
    }

    /// <summary>注册属性变更推送（<c>mpv_observe_property</c>），通过事件队列零锁读取状态，替代高频同步轮询。</summary>
    public bool ObserveProperty(ulong replyUserdata, string name, int format) =>
        _handle != 0 && Native.ObserveProperty(_handle, replyUserdata, name, format) >= 0;

    /// <summary>读取数值属性；属性当前不可用（媒体未加载、无视频等）或读取失败时为 null。</summary>
    public double? GetDouble(string name)
    {
        if (_handle == 0) return null;
        return Native.GetDouble(_handle, name, MpvEvent.FormatDouble, out var value) >= 0 && double.IsFinite(value) ? value : null;
    }

    /// <summary>读取开关属性（走原生 <c>MPV_FORMAT_FLAG</c>，零字符串分配）；不可用时为 null。</summary>
    public bool? GetFlag(string name)
    {
        if (_handle == 0) return null;
        return Native.GetFlag(_handle, name, MpvEvent.FormatFlag, out var value) >= 0 ? value != 0 : null;
    }

    /// <summary>读取文本属性；不可用或读取失败时为 null（不抛出，供轮询使用）。</summary>
    public string? TryGetText(string name)
    {
        if (_handle == 0 || Native.GetString(_handle, name, MpvEvent.FormatString, out var pointer) < 0) return null;
        try { return Marshal.PtrToStringUTF8(pointer); }
        finally { Native.Free(pointer); }
    }

    /// <summary>
    /// 非阻塞取下一个事件，不把媒体错误转成异常（由调用方按 <see cref="MpvEvent.Error"/> 决定状态）。
    /// 支持解析 <see cref="MpvEvent.PropertyChange"/>，供事件驱动状态机直接消费。
    /// </summary>
    /// <returns>队列为空时为 null。</returns>
    public MpvEvent? NextEvent()
    {
        if (_handle == 0) return null;
        var pointer = Native.WaitEvent(_handle, 0);
        var id = Marshal.ReadInt32(pointer);
        if (id == 0) return null;
        if (id == MpvEvent.EndFile)
        {
            // x64 上 mpv_event.data 位于偏移 16；mpv_event_end_file 依次为 reason、error。
            var data = Marshal.ReadIntPtr(pointer, 16);
            return data == 0 ? new MpvEvent(id, 0, 0) : new MpvEvent(id, Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
        }
        if (id == MpvEvent.PropertyChange)
        {
            // x64 上 mpv_event.reply_userdata 位于偏移 8，data 位于偏移 16；
            // mpv_event_property 依次为 name(0)、format(8)、data(16)。
            var userdata = (ulong)Marshal.ReadInt64(pointer, 8);
            var prop = Marshal.ReadIntPtr(pointer, 16);
            if (prop == 0) return new MpvEvent(id, 0, 0, userdata, MpvEvent.FormatNone);
            var format = Marshal.ReadInt32(prop, 8);
            var propData = Marshal.ReadIntPtr(prop, 16);
            if (propData == 0 || format == MpvEvent.FormatNone)
                return new MpvEvent(id, 0, 0, userdata, MpvEvent.FormatNone);
            return format switch
            {
                MpvEvent.FormatDouble => new MpvEvent(id, 0, 0, userdata, format, DoubleValue: BitConverter.Int64BitsToDouble(Marshal.ReadInt64(propData))),
                MpvEvent.FormatFlag => new MpvEvent(id, 0, 0, userdata, format, BoolValue: Marshal.ReadInt32(propData) != 0),
                MpvEvent.FormatInt64 => new MpvEvent(id, 0, 0, userdata, format, DoubleValue: Marshal.ReadInt64(propData)),
                MpvEvent.FormatString => new MpvEvent(id, 0, 0, userdata, format,
                    StringValue: Marshal.ReadIntPtr(propData) is var str && str != 0 ? Marshal.PtrToStringUTF8(str) : null),
                _ => new MpvEvent(id, 0, 0, userdata, MpvEvent.FormatNone)
            };
        }
        return new MpvEvent(id, 0, 0);
    }

    /// <summary>记录编码、解码路径和引擎输出参数；不将其推断为显示器/音响实际输出。</summary>
    /// <returns>固定白名单属性的原始值，null 表示引擎当前无法提供该属性。</returns>
    public IReadOnlyDictionary<string, string?> ReadCapabilities()
    {
        // 不读取 path、stream-open-filename、metadata 等可能携带用户信息的属性。
        string[] names = ["mpv-version", "ffmpeg-version", "current-vo", "video-format", "video-codec",
            "hwdec-current", "video-params/pixelformat", "video-params/primaries", "video-params/gamma",
            "video-target-params/primaries", "video-target-params/gamma", "audio-codec-name",
            "audio-out-params/format", "audio-out-params/channels", "aid", "sid"];
        return names.ToDictionary(name => name, GetText, StringComparer.Ordinal);
    }

    /// <summary>非阻塞消费事件并暴露解码失败；调用方每轮有限次调用以免饿死 UI。</summary>
    /// <returns>事件 ID；零表示队列暂时为空，8 表示媒体已加载。</returns>
    public int PollEvent()
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        var pointer = Native.WaitEvent(_handle, 0);
        var id = Marshal.ReadInt32(pointer);
        Check(Marshal.ReadInt32(pointer, 4), "异步事件");
        if (id == 7)
        {
            // x64 mpv_event.data 位于 16 字节；end_file 的第二个 int 是实际媒体错误。
            var data = Marshal.ReadIntPtr(pointer, 16);
            Check(Marshal.ReadInt32(data, 4), "媒体加载/解码");
        }
        if (id == 24) throw new InvalidOperationException("MPV 事件队列溢出，验证结果无效。");
        return id;
    }

    /// <summary>在 UI 线程绑定或解绑交换链；COM 失败直接传播，临时接口引用始终释放。</summary>
    /// <param name="panel">当前窗口的 WinUI SwapChainPanel。</param>
    /// <param name="swapChain">mpv 借用指针；零表示解绑，必须早于 mpv 销毁。</param>
    public static void Attach(SwapChainPanel panel, nint swapChain)
    {
        // 缓冲区已经使用物理像素，必须抵消 XAML 的合成缩放，防止高 DPI 画面再次放大并被裁切。
        if (swapChain != 0) UpdateCompositionScale(panel, swapChain);
        var iid = new Guid("63aad0b8-7c24-40ff-85a8-640d944cc325");
        var unknown = ((IWinRTObject)panel).NativeObject.ThisPtr;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in iid, out var nativePanel));
        try
        {
            var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(nativePanel), 3 * nint.Size);
            Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<SetSwapChain>(method)(nativePanel, swapChain));
        }
        finally { Marshal.Release(nativePanel); }
    }

    /// <summary>同步交换链与 XAML 的像素映射；面板 DPI/合成缩放变化及首次绑定时调用。</summary>
    /// <param name="panel">UI 线程上的实际面板，CompositionScaleX/Y 必须为有限正值。</param>
    /// <param name="swapChain">当前会话存活期间借用的非零 composition 交换链指针。</param>
    /// <returns>成功更新后返回；非法比例、缺少 IDXGISwapChain2 或 DXGI 失败直接抛出。</returns>
    public static void UpdateCompositionScale(SwapChainPanel panel, nint swapChain)
    {
        var scaleX = panel.CompositionScaleX;
        var scaleY = panel.CompositionScaleY;
        if (!float.IsFinite(scaleX) || !float.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0)
            throw new InvalidOperationException("面板合成缩放无效。");
        SetCompositionTransform(swapChain, 1f / scaleX, 1f / scaleY);
    }

    /// <summary>
    /// 直接设置 <c>IDXGISwapChain2</c> 的 DWM 合成缩放矩阵：零分配、零 GPU 阻塞。
    /// 拖动缩放窗口时用于即时平滑拉伸现有缓冲区填满面板，待拖动停稳后再一次性重建原生分辨率缓冲区。
    /// </summary>
    public static void SetCompositionTransform(nint swapChain, float scaleX, float scaleY)
    {
        if (swapChain == 0) throw new ArgumentException("交换链尚未创建。", nameof(swapChain));
        if (!float.IsFinite(scaleX) || !float.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0)
            throw new ArgumentOutOfRangeException(nameof(scaleX), "交换链缩放系数无效。");
        var iid = new Guid("a8be2ac4-199f-4946-b331-79599fb98de7");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(swapChain, in iid, out var swapChain2));
        try
        {
            // SDK dxgi1_3.h 的 IDXGISwapChain2 vtable 槽 34；Matrix3x2 对应六个顺序 float。
            var matrix = System.Numerics.Matrix3x2.CreateScale(scaleX, scaleY);
            var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(swapChain2), 34 * nint.Size);
            Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<SetMatrixTransform>(method)(swapChain2, in matrix));
        }
        finally { Marshal.Release(swapChain2); }
    }

    /// <summary>读取当前 <c>IDXGISwapChain1</c> 缓冲区的实际物理像素宽高；纯内存读取、不争用 mpv 锁。</summary>
    public static bool TryGetSwapChainSize(nint swapChain, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (swapChain == 0) return false;
        var iid = new Guid("790a45f7-0d42-4876-983a-0a55cfe6f4aa"); // IID_IDXGISwapChain1
        if (Marshal.QueryInterface(swapChain, in iid, out var swapChain1) < 0 || swapChain1 == 0) return false;
        try
        {
            // SDK dxgi1_2.h 的 IDXGISwapChain1::GetDesc1 位于 vtable 槽 18。
            var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(swapChain1), 18 * nint.Size);
            if (Marshal.GetDelegateForFunctionPointer<GetSwapChainDesc1>(method)(swapChain1, out var desc) < 0) return false;
            if (desc.Width == 0 || desc.Height == 0) return false;
            width = (int)desc.Width;
            height = (int)desc.Height;
            return true;
        }
        finally { Marshal.Release(swapChain1); }
    }

    /// <summary>对应 <c>DXGI_SWAP_CHAIN_DESC1</c>（48 字节），用于读取交换链当前缓冲区尺寸。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiSwapChainDesc1
    {
        public uint Width;
        public uint Height;
        public uint Format;
        public int Stereo;
        public uint SampleCount;
        public uint SampleQuality;
        public uint BufferUsage;
        public uint BufferCount;
        public uint Scaling;
        public uint SwapEffect;
        public uint AlphaMode;
        public uint Flags;
    }

    /// <summary>对应 IDXGISwapChain1::GetDesc1 的 ABI。</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSwapChainDesc1(nint self, out DxgiSwapChainDesc1 desc);

    /// <summary>对应 IDXGISwapChain2::SetMatrixTransform 的 ABI，仅借用输入矩阵。</summary>
    /// <param name="self">QueryInterface 获取的交换链接口，调用期间保持有效。</param>
    /// <param name="matrix">与 DXGI_MATRIX_3X2_F 布局一致的无旋转/倾斜矩阵。</param>
    /// <returns>HRESULT；负数表示参数或交换链状态不支持，调用方必须传播。</returns>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetMatrixTransform(nint self, in System.Numerics.Matrix3x2 matrix);

    /// <summary>对应 ISwapChainPanelNative::SetSwapChain 的 ABI，不转移输入指针所有权。</summary>
    /// <param name="self">QueryInterface 获得的面板接口。</param>
    /// <param name="swapChain">交换链指针或零。</param>
    /// <returns>HRESULT；负数为 COM 调用失败。</returns>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetSwapChain(nint self, nint swapChain);

    /// <summary>初始化前尝试设置非关键优化选项；旧版 libmpv 不支持时静默忽略。</summary>
    private bool TrySetOption(string name, string value) =>
        _handle != 0 && Native.SetOption(_handle, name, value) >= 0;

    /// <summary>准备 mpv 磁盘解复用缓存目录并清理异常退出遗留的临时缓存文件；磁盘可用空间不足 4 GiB 或不可写时返回 null，回退纯内存缓存。</summary>
    private static string? PrepareDemuxerCacheDirectory()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "cache", "demuxer");
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.EnumerateFiles(dir, "mpv-cache-*"))
            {
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            var root = Path.GetPathRoot(dir);
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady && drive.AvailableFreeSpace < 4L * 1024 * 1024 * 1024)
                {
                    return null;
                }
            }
            return dir;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>将 mpv 负错误码转换为可见异常，不记录可能包含敏感信息的媒体路径。</summary>
    /// <param name="code">mpv 返回码；非负为成功。</param>
    /// <param name="operation">不含凭据或路径的操作名称。</param>
    private static void Check(int code, string operation)
    {
        if (code < 0) throw new MpvException(code, operation);
    }

    /// <summary>销毁原生会话；可重复调用。调用方必须先停止轮询并解绑面板。</summary>
    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0) Native.Destroy(handle);
    }

    /// <summary>
    /// 立即摘除句柄并在后台线程执行 <c>mpv_terminate_destroy</c>，避免在 WinUI UI 线程同步等待网络线程或 D3D11 VO 退出而卡死。
    /// 调用方须已停止轮询并从 <see cref="SwapChainPanel"/> 解绑交换链。
    /// </summary>
    /// <param name="afterDestroy">原生销毁完成后在后台线程执行的清理回调（如删除临时播放列表）。</param>
    public void DisposeInBackground(Action? afterDestroy = null)
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle == 0)
        {
            afterDestroy?.Invoke();
            return;
        }
        _ = Task.Run(() =>
        {
            try { Native.Destroy(handle); }
            finally { afterDestroy?.Invoke(); }
        });
    }

    /// <summary>仅从应用目录或 System32 装载 DLL，避免 PATH 搜索引入其他版本。</summary>
    private static class Native
    {
        /// <summary>锁定构建的库名，由准备脚本校验哈希后复制到应用目录。</summary>
        private const string Library = "libmpv-2.dll";

        /// <summary>分配客户端；返回独占句柄或零，调用者负责 Destroy。</summary>
        [DllImport(Library, EntryPoint = "mpv_create", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
        internal static extern nint Create();
        /// <summary>初始化已配置客户端。</summary><param name="handle">有效客户端。</param><returns>非负成功，负数错误码。</returns>
        [DllImport(Library, EntryPoint = "mpv_initialize", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Initialize(nint handle);
        /// <summary>销毁客户端并等待内部线程退出。</summary><param name="handle">未释放的独占句柄。</param>
        [DllImport(Library, EntryPoint = "mpv_terminate_destroy", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void Destroy(nint handle);
        /// <summary>初始化前设置选项。</summary><param name="handle">客户端。</param><param name="name">选项名。</param><param name="value">UTF-8 选项值。</param><returns>mpv 状态码。</returns>
        [DllImport(Library, EntryPoint = "mpv_set_option_string", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int SetOption(nint handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
        /// <summary>运行时更新属性。</summary><param name="handle">客户端。</param><param name="name">属性名。</param><param name="value">UTF-8 值。</param><returns>mpv 状态码。</returns>
        [DllImport(Library, EntryPoint = "mpv_set_property_string", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int SetProperty(nint handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
        /// <summary>异步更新浮点属性；libmpv 立即拷贝值并返回，避免阻塞 UI 线程。</summary>
        [DllImport(Library, EntryPoint = "mpv_set_property_async", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int SetPropertyDoubleAsync(nint handle, ulong replyUserdata, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref double data);
        /// <summary>异步更新布尔属性（MPV_FORMAT_FLAG=3）。</summary>
        [DllImport(Library, EntryPoint = "mpv_set_property_async", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int SetPropertyFlagAsync(nint handle, ulong replyUserdata, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref int data);
        /// <summary>异步更新字符串属性（MPV_FORMAT_STRING=1）；libmpv 立即拷贝 UTF-8 文本后返回。</summary>
        [DllImport(Library, EntryPoint = "mpv_set_property_async", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int SetPropertyStringAsync(nint handle, ulong replyUserdata, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref nint data);
        /// <summary>订阅属性变更推送，通过事件队列接收变化，避免高频同步锁竞争。</summary>
        [DllImport(Library, EntryPoint = "mpv_observe_property", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int ObserveProperty(nint handle, ulong replyUserdata, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format);
        /// <summary>读取布尔属性（MPV_FORMAT_FLAG=3）。</summary>
        [DllImport(Library, EntryPoint = "mpv_get_property", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int GetFlag(nint handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out int value);
        /// <summary>读取 int64 属性。</summary><param name="handle">客户端。</param><param name="name">属性名。</param><param name="format">固定为 MPV_FORMAT_INT64=4。</param><param name="value">成功时的属性值，失败时不可使用。</param><returns>mpv 状态码。</returns>
        [DllImport(Library, EntryPoint = "mpv_get_property", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int GetInt64(nint handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out long value);
        /// <summary>读取 double 属性。</summary><param name="handle">客户端。</param><param name="name">属性名。</param><param name="format">MPV_FORMAT_DOUBLE=5。</param><param name="value">成功时的值。</param><returns>mpv 状态码。</returns>
        [DllImport(Library, EntryPoint = "mpv_get_property", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int GetDouble(nint handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out double value);
        /// <summary>读取 UTF-8 字符串属性；成功的 value 由调用者用 mpv_free 释放。</summary><param name="handle">客户端。</param><param name="name">属性名。</param><param name="format">MPV_FORMAT_STRING=1。</param><param name="value">成功时分配的字符串指针。</param><returns>mpv 状态码。</returns>
        [DllImport(Library, EntryPoint = "mpv_get_property", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int GetString(nint handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out nint value);
        /// <summary>释放 mpv 分配的属性字符串。</summary><param name="pointer">GetString 成功返回的指针；不可传入托管分配地址。</param>
        [DllImport(Library, EntryPoint = "mpv_free", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void Free(nint pointer);
        /// <summary>提交命令；参数内存只在调用期间借用。</summary><param name="handle">客户端。</param><param name="arguments">以空指针结束的 UTF-8 参数数组。</param><returns>mpv 状态码。</returns>
        [DllImport(Library, EntryPoint = "mpv_command", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Command(nint handle, nint arguments);
        /// <summary>异步提交命令；libmpv 内部拷贝参数后立即返回，避免阻塞 UI 线程。</summary>
        [DllImport(Library, EntryPoint = "mpv_command_async", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int CommandAsync(nint handle, ulong replyUserdata, nint arguments);
        /// <summary>取下一个事件；返回指针在下次调用前有效，不由调用者释放。</summary><param name="handle">客户端。</param><param name="timeout">等待秒数；原型只传零。</param><returns>mpv_event 借用指针，空队列返回 ID 为零的事件。</returns>
        [DllImport(Library, EntryPoint = "mpv_wait_event", CallingConvention = CallingConvention.Cdecl)]
        internal static extern nint WaitEvent(nint handle, double timeout);
    }
}
