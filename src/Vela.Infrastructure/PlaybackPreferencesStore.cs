using System.Text.Json;

using System.Globalization;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>应用级播放偏好；容量为 MiB，时间及跳转间隔为秒。VideoOutput 为 null 时使用自动输出及 auto 色调映射，色彩配置仅在新建视频引擎时应用。</summary>
public sealed record PlaybackPreferences(int Mebibytes = 200, int Seconds = 180, int SeekBackwardSeconds = 10, int SeekForwardSeconds = 10,
    bool SkipIntroEnabled = true, bool ChapterMarkersEnabled = true, bool PrefetchNextEpisodeEnabled = true, double HoldPlaybackSpeed = 2,
    IReadOnlyDictionary<string, string>? SubtitleStyle = null, string HardwareDecoding = "auto-safe", VideoProcessingSettings? VideoProcessing = null,
    bool StartMaximized = false, string AudioDevice = "auto", bool PlayerGesturesEnabled = true, bool ProgressSeekGestureEnabled = true, bool VolumeBrightnessGesturesEnabled = true, bool ZoomGestureEnabled = true,
    VideoOutputSettings? VideoOutput = null)
{
    public void Validate()
    {
        if (!IsValidAudioDevice(AudioDevice)) throw new InvalidDataException("音频输出设备标识无效。");
        VideoProcessing?.Validate();
        VideoOutput?.CreateOptions();
        if (HardwareDecoding is not ("auto-safe" or "no" or "d3d11va" or "d3d11va-copy"))
            throw new InvalidDataException("解码模式无效。");
        if (HoldPlaybackSpeed is not (1.5 or 2 or 2.5 or 3)) throw new InvalidDataException("长按倍速超出允许档位。");
        if (Mebibytes is < 50 or > 500 || Seconds is < 30 or > 900)
            throw new InvalidDataException("播放缓存设置超出允许范围。");
        if (SeekBackwardSeconds is < 5 or > 30 || SeekForwardSeconds is < 5 or > 30)
            throw new InvalidDataException("播放跳转间隔超出允许范围。");
        if (SubtitleStyle is not null) ValidateSubtitleStyle(SubtitleStyle);
    }

    /// <summary>只校验可持久化的设备标识格式；设备当前是否存在必须用引擎枚举结果核对。</summary>
    public static bool IsValidAudioDevice(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 1024 && !value.Any(char.IsControl);

    /// <summary>只允许完整的无凭据字幕样式；null 沿用应用会话默认值（字幕缩放 1.5），禁止扩展为任意 MPV 选项。</summary>
    private static void ValidateSubtitleStyle(IReadOnlyDictionary<string, string> style)
    {
        (string Name, double Minimum, double Maximum)[] numbers = [("sub-delay", -10, 10), ("sub-scale", 0.25, 5),
            ("sub-pos", 0, 100), ("sub-font-size", 8, 120), ("sub-outline-size", 0, 10), ("sub-shadow-offset", 0, 10)];
        string[] colors = ["sub-color", "sub-back-color", "sub-outline-color"];
        var names = numbers.Select(number => number.Name).Concat(colors).Concat(["sub-border-style", "sub-ass-override"]).ToArray();
        if (style.Count != names.Length || style.Keys.Any(name => !names.Contains(name, StringComparer.Ordinal)))
            throw new InvalidDataException("字幕样式字段不完整或包含未知选项。");
        foreach (var (name, minimum, maximum) in numbers)
            if (!style.TryGetValue(name, out var text) || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                !double.IsFinite(value) || value < minimum || value > maximum)
                throw new InvalidDataException("字幕样式数值超出允许范围。");
        foreach (var name in colors)
            if (!style.TryGetValue(name, out var color) || color is null || color.Length != 9 || color[0] != '#' ||
                color.Skip(1).Any(character => !Uri.IsHexDigit(character)) ||
                !uint.TryParse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                throw new InvalidDataException("字幕样式颜色无效。");
        if (style["sub-border-style"] is not ("outline-and-shadow" or "opaque-box" or "background-box") ||
            style["sub-ass-override"] is not ("no" or "yes" or "scale" or "force" or "strip"))
            throw new InvalidDataException("字幕样式模式无效。");
    }
}

/// <summary>进程内串行读写无凭据的播放偏好并原子替换文件；仅读取不存在的文件时使用默认值，损坏记录报错。</summary>
public sealed class PlaybackPreferencesStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly string _path;
    public PlaybackPreferencesStore(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("偏好路径必须为绝对路径。", nameof(path));
        _path = path;
    }

    public async Task<PlaybackPreferences> LoadAsync()
    {
        await Gate.WaitAsync();
        try { return await LoadCoreAsync(); }
        finally { Gate.Release(); }
    }

    private async Task<PlaybackPreferences> LoadCoreAsync()
    {
        string json;
        try { json = await File.ReadAllTextAsync(_path); }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
        var value = JsonSerializer.Deserialize<PlaybackPreferences>(json)
            ?? throw new InvalidDataException("播放设置为空。");
        value.Validate();
        return value;
    }

    /// <summary>显式替换完整偏好；面板只修改部分字段时应使用 UpdateAsync，避免覆盖其他窗口的更新。</summary>
    public async Task SaveAsync(PlaybackPreferences value)
    {
        await Gate.WaitAsync();
        try { await SaveCoreAsync(value); }
        finally { Gate.Release(); }
    }

    /// <summary>在进程内串行读取最新值、修改指定字段并原子保存；失败保留原文件，不同步其他窗口的当前播放状态。</summary>
    /// <param name="update">同步修改函数，不得再次调用本存储；相同字段最后一次成功更新优先。</param>
    /// <returns>实际保存的完整偏好。损坏文件、修改函数或保存失败均向调用方抛出。</returns>
    public async Task<PlaybackPreferences> UpdateAsync(Func<PlaybackPreferences, PlaybackPreferences> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        await Gate.WaitAsync();
        try
        {
            var value = update(await LoadCoreAsync());
            await SaveCoreAsync(value);
            return value;
        }
        finally { Gate.Release(); }
    }

    private async Task SaveCoreAsync(PlaybackPreferences value)
    {
        ArgumentNullException.ThrowIfNull(value);
        value.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(value));
            File.Move(temporary, _path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
