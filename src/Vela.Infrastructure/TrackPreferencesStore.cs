using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>本地账号隔离的轨道记忆；每个条目/版本和剧集各自原子保存，不含媒体地址或凭据。</summary>
public sealed class TrackPreferencesStore
{
    private readonly string _directory;
    private readonly Guid _accountId;
    // 多个播放器窗口切换时串行合并偏好，防止同进程旧写入覆盖刚选择的另一种轨道。
    private static readonly SemaphoreSlim Writes = new(1);
    public sealed record Preferences(RememberedTrack? Audio = null, RememberedTrack? Subtitle = null);

    public TrackPreferencesStore(string directory, Guid accountId)
    {
        if (!Path.IsPathFullyQualified(directory) || accountId == Guid.Empty) throw new ArgumentException("轨道记忆需要绝对目录与有效账号。");
        _directory = directory;
        _accountId = accountId;
    }

    /// <summary>先匹配本剧集最新特征，失败再匹配当前条目版本；无匹配不猜测索引。损坏记录直接失败。</summary>
    public async Task<(PlaybackTrackSelection Selection, bool Unmatched)> RecallAsync(string itemId, PlaybackSource source, string? seriesId, CancellationToken token)
    {
        var item = await ReadAsync(Key("item", itemId, source.Id), token);
        var series = string.IsNullOrWhiteSpace(seriesId) ? new Preferences() : await ReadAsync(Key("series", seriesId, ""), token);
        var audio = PlaybackTrackMatching.Match(source.Tracks, "Audio", series.Audio, false) ?? PlaybackTrackMatching.Match(source.Tracks, "Audio", item.Audio, true);
        var subtitle = PlaybackTrackMatching.Match(source.Tracks, "Subtitle", series.Subtitle, false) ?? PlaybackTrackMatching.Match(source.Tracks, "Subtitle", item.Subtitle, true);
        return (new(source.Id, audio, subtitle),
            audio is null && (item.Audio is not null || series.Audio is not null) || subtitle is null && (item.Subtitle is not null || series.Subtitle is not null));
    }

    /// <summary>只记录用户已成功应用的选择；null 不改另一种轨道，字幕 -1 明确关闭。两个文件分别原子提交，部分失败仍抛错。</summary>
    public async Task RememberAsync(string itemId, PlaybackSource source, string? seriesId, int? audioIndex, int? subtitleIndex, CancellationToken token)
    {
        RememberedTrack? Choice(int? index, string type)
        {
            if (index is null) return null;
            if (index == -1 && type == "Subtitle") return new(-1, null);
            var matches = source.Tracks.Where(track => track.Type == type && track.Index == index).ToArray();
            if (matches.Length != 1) throw new InvalidDataException("轨道不存在或索引重复，不能保存。");
            return new(index.Value, matches[0].Fingerprint);
        }
        var audio = Choice(audioIndex, "Audio");
        var subtitle = Choice(subtitleIndex, "Subtitle");
        if (audio is null && subtitle is null) return;
        await Writes.WaitAsync(token);
        try
        {
            await MergeAsync(Key("item", itemId, source.Id), audio, subtitle, token);
            if (!string.IsNullOrWhiteSpace(seriesId)) await MergeAsync(Key("series", seriesId, ""), audio, subtitle, token);
        }
        finally { Writes.Release(); }
    }

    /// <summary>清除当前版本及共用剧集偏好，可用于恢复损坏记录；其他单集的独立偏好保留。逐文件失败向上传播。</summary>
    public async Task ResetAsync(string itemId, string sourceId, string? seriesId, CancellationToken token)
    {
        await Writes.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            File.Delete(Key("item", itemId, sourceId));
            if (!string.IsNullOrWhiteSpace(seriesId)) File.Delete(Key("series", seriesId, ""));
        }
        finally { Writes.Release(); }
    }

    private string Key(string scope, string itemId, string sourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        var identity = JsonSerializer.Serialize(new[] { _accountId.ToString("N"), scope, itemId, sourceId });
        return Path.Combine(_directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))) + ".json");
    }

    private static async Task<Preferences> ReadAsync(string path, CancellationToken token)
    {
        string json;
        try { json = await File.ReadAllTextAsync(path, token); }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
        var preferences = JsonSerializer.Deserialize<Preferences>(json) ?? throw new InvalidDataException("轨道记忆为空。");
        Validate(preferences.Audio, false);
        Validate(preferences.Subtitle, true);
        return preferences;
    }

    private static void Validate(RememberedTrack? track, bool subtitle)
    {
        if (track is null) return;
        if (subtitle && track.Index == -1 && track.Fingerprint is null) return;
        if (track.Index < 0 || track.Fingerprint is not { Language: not null, Title: not null, Codec: not null } fingerprint || fingerprint.Channels is <= 0)
            throw new InvalidDataException("轨道记忆格式无效。");
    }

    private static async Task MergeAsync(string path, RememberedTrack? audio, RememberedTrack? subtitle, CancellationToken token)
    {
        var previous = await ReadAsync(path, token);
        var updated = previous with { Audio = audio ?? previous.Audio, Subtitle = subtitle ?? previous.Subtitle };
        Validate(updated.Audio, false);
        Validate(updated.Subtitle, true);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(updated), token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
