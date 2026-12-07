using Microsoft.UI.Xaml;
using Vela.Core;
using Vela.Data;
using Vela.Player;

namespace Vela.App;

/// <summary>设置 → 播放设置。</summary>
internal sealed class PlaybackSettingsScreen : Screen
{
    public override string Title => "播放设置";

    protected override UIElement Build()
    {
        var player = App.PlayerPreferences;
        return Page(
            SettingsUi.Group(PageMargin, "内核与缓冲",
                SettingsUi.Card("\uE950", "播放内核", "自动默认使用 libmpv 直放；下次起播时生效。",
                    SettingsUi.Choice(SettingsUi.Titled<PlaybackEngineMode>(v => v.Title()), player.EngineMode, v => player.EngineMode = v, "播放内核")),
                SettingsUi.Card("\uE823", "预缓冲时长", "前向缓存秒数，弱网环境可调大；下次起播时生效。",
                    SettingsUi.Choice(PlayerPreferences.ForwardBufferOptions.Select(s => (s, s == 0 ? "自动" : $"{s} 秒")),
                        player.ForwardBufferSeconds, v => player.ForwardBufferSeconds = v, "预缓冲时长")),
                SettingsUi.Card("\uE896", "预加载下一集", "进度超过该比例时提前准备下一集码流，切集更快。",
                    SettingsUi.Choice(PlayerPreferences.PreloadOptions.Select(p => (p, p == 0 ? "禁用" : $"{p}%")),
                        player.PreloadNextPercent, v => player.PreloadNextPercent = v, "预加载下一集"))),
            SettingsUi.Group(PageMargin, "续播与跳转",
                SettingsUi.Card("\uE81C", "从上次进度继续", "关闭后每次都从头播放。",
                    SettingsUi.Toggle(player.ResumePlayback, v => player.ResumePlayback = v, "从上次进度继续")),
                SettingsUi.Card("\uE893", "自动播放下一集", "一集结束后倒计时自动播放下一集。",
                    SettingsUi.Toggle(player.AutoPlayNext, v => player.AutoPlayNext = v, "自动播放下一集")),
                SettingsUi.Card("\uE8D8", "自动跳过片头 / 回顾", "关闭时只显示「跳过片头」按钮。",
                    SettingsUi.Toggle(player.AutoSkipIntro, v => player.AutoSkipIntro = v, "自动跳过片头")),
                SettingsUi.Card("\uE7BA", "跳过前先提示", "提示期间可取消自动跳过。",
                    SettingsUi.Toggle(player.HintBeforeSkip, v => player.HintBeforeSkip = v, "跳过前先提示")),
                SettingsUi.Card("\uED3C", "快退秒数", null,
                    SettingsUi.Choice(PlayerPreferences.SeekIntervals.Select(s => (s, $"{s} 秒")), player.SeekBackwardSeconds, v => player.SeekBackwardSeconds = v, "快退秒数")),
                SettingsUi.Card("\uED3D", "快进秒数", null,
                    SettingsUi.Choice(PlayerPreferences.SeekIntervals.Select(s => (s, $"{s} 秒")), player.SeekForwardSeconds, v => player.SeekForwardSeconds = v, "快进秒数")),
                SettingsUi.Card("\uE8B0", "精准定位", "跳转到确切帧；关闭时跳到最近关键帧，远程片源更快。",
                    SettingsUi.Toggle(player.PreciseSeek, v => player.PreciseSeek = v, "精准定位"))));
    }
}

/// <summary>设置 → 视频设置。</summary>
internal sealed class VideoSettingsScreen : Screen
{
    public override string Title => "视频设置";

    protected override UIElement Build()
    {
        var player = App.PlayerPreferences;
        return Page(
            SettingsUi.Group(PageMargin, "解码与渲染（libmpv）",
                SettingsUi.Card("\uE964", "首选解码方式", "硬解走 D3D11VA；下次起播时生效。",
                    SettingsUi.Choice(SettingsUi.Titled<DecodeMode>(v => v.Title()), player.DecodeMode, v => player.DecodeMode = v, "首选解码方式")),
                SettingsUi.Card("\uE950", "软解线程数", "仅软解码时生效，0 为按 CPU 核心自动分配。",
                    SettingsUi.Choice(PlayerPreferences.DecodeThreadOptions.Select(t => (t, t == 0 ? "自动" : $"{t} 线程")),
                        player.SoftwareDecodeThreads, v => player.SoftwareDecodeThreads = v, "软解线程数")),
                SettingsUi.Card("\uE7F4", "mpv 渲染器", "高质量 (gpu-next) 支持杜比视界映射与 HDR 输出；兼容 (gpu) 负载更轻。",
                    SettingsUi.Choice(SettingsUi.Titled<MpvRenderer>(v => v.Title()), player.Renderer, v => player.Renderer = v, "mpv 渲染器")),
                SettingsUi.Card("\uE706", "HDR 输出模式", "需在 Windows 显示设置中开启「使用 HDR」；下次起播生效。",
                    SettingsUi.Choice(SettingsUi.Titled<HdrOutputMode>(v => v.Title()), player.HdrOutput, v => player.HdrOutput = v, "HDR 输出模式"))),
            SettingsUi.Group(PageMargin, "截图",
                SettingsUi.Card("\uE722", "截图格式", null,
                    SettingsUi.Choice([(ScreenshotFormat.Png, "PNG（无损）"), (ScreenshotFormat.Jpg, "JPEG")],
                        player.ScreenshotFormat, v => player.ScreenshotFormat = v, "截图格式")),
                SettingsUi.Card("\uE722", "JPEG 质量", "仅 JPEG 格式生效。",
                    SettingsUi.Choice(((double, string)[])[(0.6, "60%"), (0.8, "80%（默认）"), (0.9, "90%"), (1.0, "100%")],
                        player.ScreenshotQuality, v => player.ScreenshotQuality = v, "JPEG 质量")),
                SettingsUi.Card("\uEB9F", "自动保存到图片库", "开启后直接保存至「图片\\Vela」。",
                    SettingsUi.Toggle(player.ScreenshotSavesToPhotos, v => player.ScreenshotSavesToPhotos = v, "自动保存到图片库"))));
    }
}

/// <summary>设置 → 音频设置。</summary>
internal sealed class AudioSettingsScreen : Screen
{
    public override string Title => "音频设置";

    protected override UIElement Build()
    {
        var player = App.PlayerPreferences;
        return Page(
            SettingsUi.Group(PageMargin, "音轨偏好",
                SettingsUi.Card("\uE8D6", "记住音轨", "记住在某部作品中手动选择的音轨语言。",
                    SettingsUi.Toggle(player.RememberAudioTrack, v => player.RememberAudioTrack = v, "记住音轨")),
                SettingsUi.Card("\uE8D6", "首选音轨语言", null,
                    SettingsUi.Language(player.PreferredAudioLanguage, v => player.PreferredAudioLanguage = v, "首选音轨语言"))),
            SettingsUi.Group(PageMargin, "多声道与直通",
                SettingsUi.Card("\uE7F6", "杜比全景声 (E-AC-3)", "关闭后服务器将 E-AC-3 转为 AC-3 / AAC；下次起播生效。",
                    SettingsUi.Toggle(player.EnableAtmos, v => player.EnableAtmos = v, "杜比全景声")),
                SettingsUi.Card("\uE7F6", "多声道原样输出", "关闭后服务器下混为立体声；下次起播生效。",
                    SettingsUi.Toggle(player.NativeAudio, v => player.NativeAudio = v, "多声道原样输出")),
                SettingsUi.Card("\uE7F5", "音频直通 (WASAPI / S/PDIF)", "仅 mpv：杜比 / DTS 原样送给功放或回音壁解码；无接收器时请保持关闭。",
                    SettingsUi.Toggle(player.AudioPassthrough, v => player.AudioPassthrough = v, "音频直通"))));
    }
}

/// <summary>设置 → 字幕设置。</summary>
internal sealed class SubtitleSettingsScreen : Screen
{
    public override string Title => "字幕设置";

    protected override UIElement Build()
    {
        var player = App.PlayerPreferences;
        return Page(
            SettingsUi.Group(PageMargin, "字幕选择",
                SettingsUi.Card("\uED1E", "记住字幕", "记住在某部作品中手动选择的字幕语言或关闭状态。",
                    SettingsUi.Toggle(player.RememberSubtitle, v => player.RememberSubtitle = v, "记住字幕")),
                SettingsUi.Card("\uED1E", "首选字幕语言", null,
                    SettingsUi.Language(player.PreferredSubtitleLanguage, v => player.PreferredSubtitleLanguage = v, "首选字幕语言"))),
            SettingsUi.Group(PageMargin, "字幕样式",
                SettingsUi.Card("\uE8D2", "字幕字号", "同时适用于 libmpv (libass) 与系统内核 WebVTT 渲染。",
                    SettingsUi.Choice(((double, string)[])[(0.8, "小 (0.8×)"), (1.0, "标准 (1.0×)"), (1.25, "大 (1.25×)"), (1.5, "特大 (1.5×)"), (2.0, "最大 (2.0×)")],
                        player.SubtitleScale, v => player.SubtitleScale = v, "字幕字号")),
                SettingsUi.Card("\uE74A", "距画面底部距离", "向上抬升字幕以避让底部控制栏。",
                    SettingsUi.Choice(((double, string)[])[(0, "底部（默认）"), (40, "稍高"), (80, "较高"), (140, "更高"), (200, "最高")],
                        player.SubtitleBottomOffset, v => player.SubtitleBottomOffset = v, "字幕底部距离"))));
    }
}

/// <summary>设置 → 键鼠与触控手势。</summary>
internal sealed class InputSettingsScreen : Screen
{
    public override string Title => "键鼠与触控手势";

    protected override UIElement Build()
    {
        var player = App.PlayerPreferences;
        return Page(
            SettingsUi.Group(PageMargin, "鼠标与键盘",
                SettingsUi.Card("\uE962", "左键单击", null, SettingsUi.Choice(SettingsUi.Titled<MouseClickAction>(v => v.Title()), player.LeftClickAction, v => player.LeftClickAction = v, "左键单击")),
                SettingsUi.Card("\uE962", "左键双击", null, SettingsUi.Choice(SettingsUi.Titled<MouseClickAction>(v => v.Title()), player.LeftDoubleClickAction, v => player.LeftDoubleClickAction = v, "左键双击")),
                SettingsUi.Card("\uE962", "右键单击", null, SettingsUi.Choice(SettingsUi.Titled<MouseClickAction>(v => v.Title()), player.RightClickAction, v => player.RightClickAction = v, "右键单击")),
                SettingsUi.Card("\uE962", "右键双击", null, SettingsUi.Choice(SettingsUi.Titled<MouseClickAction>(v => v.Title()), player.RightDoubleClickAction, v => player.RightDoubleClickAction = v, "右键双击")),
                SettingsUi.Card("\uE765", "长按 ← 的倍速", "松开恢复；短按仍为快退。",
                    SettingsUi.Choice(PlayerPreferences.KeyHoldSpeedOptions.Select(r => (r, $"{r:0.##}×")), player.KeyHoldLeftSpeed, v => player.KeyHoldLeftSpeed = v, "长按左键倍速")),
                SettingsUi.Card("\uE765", "长按 → 的倍速", "松开恢复；短按仍为快进。",
                    SettingsUi.Choice(PlayerPreferences.KeyHoldSpeedOptions.Select(r => (r, $"{r:0.##}×")), player.KeyHoldRightSpeed, v => player.KeyHoldRightSpeed = v, "长按右键倍速")),
                SettingsUi.Card("\uE765", "数字键切换倍速", "0 为 0.5×，1–4 为对应倍速。",
                    SettingsUi.Toggle(player.DigitKeysSetSpeed, v => player.DigitKeysSetSpeed = v, "数字键切换倍速"))),
            SettingsUi.Group(PageMargin, "触屏手势（二合一 / 触控屏）",
                SettingsUi.Card("\uE815", "启用触屏手势", "关闭后触摸仅显隐控制栏。",
                    SettingsUi.Toggle(player.TouchGestures, v => player.TouchGestures = v, "启用触屏手势")),
                SettingsUi.Section("\uE815", "触控手势细项", "横向拖动进度、左侧亮度、右侧音量、双击与捏合缩放。",
                    SettingsUi.Row(null, "横滑调整进度", null, SettingsUi.Toggle(player.EnableSwipeSeek, v => player.EnableSwipeSeek = v, "横滑进度")),
                    SettingsUi.Row(null, "左侧上下滑动调亮度", null, SettingsUi.Toggle(player.EnableBrightnessSwipe, v => player.EnableBrightnessSwipe = v, "左侧滑调亮度")),
                    SettingsUi.Row(null, "右侧上下滑动调音量", null, SettingsUi.Toggle(player.EnableVolumeSwipe, v => player.EnableVolumeSwipe = v, "右侧滑调音量")),
                    SettingsUi.Row(null, "双指捏合缩放画面", null, SettingsUi.Toggle(player.PinchToZoom, v => player.PinchToZoom = v, "双指捏合缩放")),
                    SettingsUi.Row(null, "中间区域双击", null, SettingsUi.Choice(SettingsUi.Titled<PlayerTapAction>(v => v.Title()), player.DoubleTapCenter, v => player.DoubleTapCenter = v, "中间双击")),
                    SettingsUi.Row(null, "两侧区域双击", null, SettingsUi.Choice(SettingsUi.Titled<PlayerTapAction>(v => v.Title()), player.DoubleTapSides, v => player.DoubleTapSides = v, "两侧双击")))));
    }
}

/// <summary>设置 → 界面偏好（播放器 OSD、按钮显隐与控制层）。</summary>
internal sealed class InterfaceSettingsScreen : Screen
{
    public override string Title => "界面偏好";

    protected override UIElement Build()
    {
        var player = App.PlayerPreferences;
        return Page(
            SettingsUi.Group(PageMargin, "控制层与预览",
                SettingsUi.Card("\uE769", "控制栏自动隐藏", "指针移出播放器窗口时 1 秒后自动隐藏。",
                    SettingsUi.Choice(PlayerPreferences.AutoHideOptions.Select(s => (s, s == 0 ? "不自动隐藏" : $"{s} 秒")),
                        player.AutoHideSeconds, v => player.AutoHideSeconds = v, "控制栏自动隐藏")),
                SettingsUi.Card("\uE823", "进度条右侧时间", null,
                    SettingsUi.Choice(SettingsUi.Titled<ProgressTimeMode>(v => v.Title()), player.ProgressTimeMode, v => player.ProgressTimeMode = v, "进度条右侧时间")),
                SettingsUi.Card("\uE8B2", "拖动进度预览", "直放时在本地抽取预览帧。",
                    SettingsUi.Choice(SettingsUi.Titled<ScrubPreviewMode>(v => v.Title()), player.ScrubPreview, v => player.ScrubPreview = v, "拖动进度预览")),
                SettingsUi.Card("\uE706", "播放器独立画面亮度", "仅对视频画面做软件增益，不改变显示器硬件亮度（仅 mpv）。",
                    SettingsUi.Toggle(player.IndependentBrightness, v => player.IndependentBrightness = v, "播放器独立画面亮度"))),
            SettingsUi.Group(PageMargin, "OSD 与控制栏按钮",
                SettingsUi.Section("\uE946", "OSD 信息显示", "播放时在画面左上角叠加实时状态。",
                    SettingsUi.Row(null, "系统时间", null, SettingsUi.Toggle(player.OsdClock, v => player.OsdClock = v, "OSD 系统时间")),
                    SettingsUi.Row(null, "帧率", null, SettingsUi.Toggle(player.OsdFrameRate, v => player.OsdFrameRate = v, "OSD 帧率")),
                    SettingsUi.Row(null, "网速", "整台设备的下行速率。", SettingsUi.Toggle(player.OsdNetworkSpeed, v => player.OsdNetworkSpeed = v, "OSD 网速")),
                    SettingsUi.Row(null, "倍速", null, SettingsUi.Toggle(player.OsdPlaybackSpeed, v => player.OsdPlaybackSpeed = v, "OSD 倍速")),
                    SettingsUi.Row(null, "播放时间", null, SettingsUi.Toggle(player.OsdPlaybackTime, v => player.OsdPlaybackTime = v, "OSD 播放时间")),
                    SettingsUi.Row(null, "CPU 占用", "Vela 进程占用。", SettingsUi.Toggle(player.OsdCpuUsage, v => player.OsdCpuUsage = v, "OSD CPU 占用")),
                    SettingsUi.Row(null, "电量", null, SettingsUi.Toggle(player.OsdBattery, v => player.OsdBattery = v, "OSD 电量")),
                    SettingsUi.Row(null, "文字背景", null, SettingsUi.Toggle(player.OsdTextBackground, v => player.OsdTextBackground = v, "OSD 文字背景")),
                    SettingsUi.Row(null, "文字大小", null, SettingsUi.Choice(SettingsUi.Titled<OsdTextSize>(v => v.Title()), player.OsdTextSize, v => player.OsdTextSize = v, "OSD 文字大小")),
                    SettingsUi.Row(null, "贴近窗口边缘", null, SettingsUi.Toggle(player.OsdHugEdges, v => player.OsdHugEdges = v, "OSD 贴近边缘"))),
                SettingsUi.Section("\uE8FD", "控制栏按钮显隐", "自定义播放器底部控制坞与「更多」菜单条目。",
                    SettingsUi.Row(null, "播放 / 暂停", null, SettingsUi.Toggle(player.ButtonPlayPause, v => player.ButtonPlayPause = v, "按钮 播放暂停")),
                    SettingsUi.Row(null, "快退 / 快进", null, SettingsUi.Toggle(player.ButtonSeek, v => player.ButtonSeek = v, "按钮 快退快进")),
                    SettingsUi.Row(null, "上一集 / 下一集", null, SettingsUi.Toggle(player.ButtonSwitchMedia, v => player.ButtonSwitchMedia = v, "按钮 上下集")),
                    SettingsUi.Row(null, "倍速", null, SettingsUi.Toggle(player.ButtonSpeed, v => player.ButtonSpeed = v, "按钮 倍速")),
                    SettingsUi.Row(null, "章节", null, SettingsUi.Toggle(player.ButtonChapters, v => player.ButtonChapters = v, "按钮 章节")),
                    SettingsUi.Row(null, "截图", null, SettingsUi.Toggle(player.ButtonScreenshot, v => player.ButtonScreenshot = v, "按钮 截图")),
                    SettingsUi.Row(null, "旋转", null, SettingsUi.Toggle(player.ButtonRotate, v => player.ButtonRotate = v, "按钮 旋转")),
                    SettingsUi.Row(null, "小窗与画中画", null, SettingsUi.Toggle(player.ButtonPictureInPicture, v => player.ButtonPictureInPicture = v, "按钮 画中画")))));
    }
}

/// <summary>设置 → 媒体库配置（完整对齐 specs/ia-and-settings.md §3 全部定制项）。</summary>
internal sealed class LibrarySettingsScreen : Screen
{
    public override string Title => "媒体库配置";

    protected override UIElement Build()
    {
        var library = App.LibraryPreferences;
        var isEmby = App.Servers.ActiveServer?.Kind == MediaServerKind.Emby;
        var listRows = new List<UIElement>
        {
            SettingsUi.Card("\uE8F1", "合并多版本", "按 TMDB / IMDb 精确合并同一部电影的多个文件版本（默认开启）。",
                SettingsUi.Toggle(library.MergeVersions, v => library.MergeVersions = v, "合并多版本")),
            SettingsUi.Card("\uE7F4", "视频首选版本", "进入详情页与默认播放时优先选中的版本策略。",
                SettingsUi.Choice(SettingsUi.Titled<MediaVersionPreference>(v => v.Title()), library.PreferredVersion, v => library.PreferredVersion = v, "视频首选版本")),
            SettingsUi.Card("\uE8B7", "列表中显示合集", "电影库将属于合集的影片折叠为合集条目。",
                SettingsUi.Toggle(library.ShowCollections, v => library.ShowCollections = v, "列表中显示合集")),
            SettingsUi.Card("\uE8A9", "混合内容默认视图", "未指定类型的混合库打开时默认进入文件夹或全部。",
                SettingsUi.Choice(SettingsUi.Titled<MixedContentView>(v => v.Title()), library.MixedContentView, v => library.MixedContentView = v, "混合内容默认视图"))
        };
        if (isEmby)
        {
            listRows.Add(SettingsUi.Card("\uE790", "Emby 海报增强器", "开启时使用 Emby 服务器生成的角标/增强海报；关闭后请求纯净原图。",
                SettingsUi.Toggle(library.EmbyPosterEnhancer, v => library.EmbyPosterEnhancer = v, "Emby 海报增强器")));
        }

        return Page(
            SettingsUi.Group(PageMargin, "首页配置",
                SettingsUi.Card("\uE80F", "显示我的媒体", "在首页展示媒体库快捷入口行。",
                    SettingsUi.Toggle(library.ShowMyMedia, v => library.ShowMyMedia = v, "显示我的媒体")),
                SettingsUi.Card("\uE8B9", "显示影院展台轮播", "在首页顶部展示精选影片与即点即播操作坞。",
                    SettingsUi.Toggle(library.ShowHero, v => library.ShowHero = v, "显示首页轮播")),
                SettingsUi.Card("\uE91B", "轮播图展示样式", "宽屏下自动呈现影院横版展台，紧凑窗按此偏好切换。",
                    SettingsUi.Choice(SettingsUi.Titled<ArtworkStyle>(v => v.Title()), library.HeroStyle, v => library.HeroStyle = v, "轮播样式")),
                SettingsUi.Card("\uE740", "轮播高度", null,
                    SettingsUi.Choice(SettingsUi.Titled<HeroSize>(v => v.Title()), library.HeroSize, v => library.HeroSize = v, "轮播高度")),
                SettingsUi.Card("\uE768", "轮播自动播放预告片", "在非计费网络下静音播放服务器本地预告片（默认关闭）。",
                    SettingsUi.Toggle(library.AutoplayTrailers, v => library.AutoplayTrailers = v, "轮播自动播放预告片")),
                SettingsUi.Card("\uED1A", "隐藏已观看项目", "隐藏首页展台、最近添加与风格分区中已看完的条目。",
                    SettingsUi.Toggle(library.HideWatched, v => library.HideWatched = v, "隐藏已观看项目"))),
            SettingsUi.Group(PageMargin, "继续观看",
                SettingsUi.Card("\uE81C", "显示继续观看", null,
                    SettingsUi.Toggle(library.ShowResume, v => library.ShowResume = v, "显示继续观看")),
                SettingsUi.Card("\uE893", "显示接下来观看", null,
                    SettingsUi.Toggle(library.ShowNextUp, v => library.ShowNextUp = v, "显示接下来观看")),
                SettingsUi.Card("\uEB9F", "使用「集」图片", "关闭时继续观看卡片使用剧集背景图。",
                    SettingsUi.Toggle(library.UseEpisodeImages, v => library.UseEpisodeImages = v, "使用集图片")),
                SettingsUi.Card("\uE768", "显示直接播放按钮", "在继续观看卡片画面中央常驻播放按钮，一键续播。",
                    SettingsUi.Toggle(library.ShowPlayButton, v => library.ShowPlayButton = v, "显示直接播放按钮"))),
            SettingsUi.Group(PageMargin, "列表与版本", [.. listRows]),
            SettingsUi.Group(PageMargin, "详情页与海报偏好",
                SettingsUi.Card("\uEB9F", "详情页头图展示", null,
                    SettingsUi.Choice(SettingsUi.Titled<ArtworkStyle>(v => v.Title()), library.DetailHeaderStyle, v => library.DetailHeaderStyle = v, "详情页头图")),
                SettingsUi.Card("\uE8E3", "海报标题对齐", null,
                    SettingsUi.Choice(SettingsUi.Titled<TitleAlignment>(v => v.Title()), library.TitleAlignment, v => library.TitleAlignment = v, "海报标题对齐")),
                SettingsUi.Card("\uE734", "显示社区评分", null,
                    SettingsUi.Toggle(library.ShowRating, v => library.ShowRating = v, "显示社区评分")),
                SettingsUi.Card("\uE73E", "显示已播放标记", null,
                    SettingsUi.Toggle(library.ShowPlayedMark, v => library.ShowPlayedMark = v, "显示已播放标记")),
                SettingsUi.Card("\uE8FD", "显示剩余播放数量", null,
                    SettingsUi.Toggle(library.ShowUnplayedCount, v => library.ShowUnplayedCount = v, "显示剩余播放数量")),
                SettingsUi.Section("\uE8A9", "详情页分区显隐", "自定义详情页展示哪些内容区块。",
                    SettingsUi.Row(null, "演职人员", null, SettingsUi.Toggle(library.ShowCast, v => library.ShowCast = v, "显示演职人员")),
                    SettingsUi.Row(null, "选集指示器（季与单集）", null, SettingsUi.Toggle(library.ShowEpisodeIndicator, v => library.ShowEpisodeIndicator = v, "显示选集")),
                    SettingsUi.Row(null, "媒体信息", null, SettingsUi.Toggle(library.ShowMediaInfo, v => library.ShowMediaInfo = v, "显示媒体信息")),
                    SettingsUi.Row(null, "豆瓣链接", null, SettingsUi.Toggle(library.ShowDoubanLink, v => library.ShowDoubanLink = v, "显示豆瓣链接")),
                    SettingsUi.Row(null, "类似作品", null, SettingsUi.Toggle(library.ShowSimilar, v => library.ShowSimilar = v, "显示类似作品")))));
    }
}
