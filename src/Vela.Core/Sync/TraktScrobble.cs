namespace Vela.Core;

public enum TraktScrobbleAction { Start, Pause, Stop }

/// <summary>Trakt scrobble 的识别信息：只用 provider id，不按标题匹配；没有可用 id 的条目不同步。</summary>
public static class TraktScrobble
{
    /// <summary>接口路径中的动作名（<c>start</c> / <c>pause</c> / <c>stop</c>）。</summary>
    public static string ApiName(this TraktScrobbleAction action) => action.ToString().ToLowerInvariant();

    /// <summary>
    /// 生成 scrobble 请求体（不含 progress），形如 <c>{"movie": {"ids": {"tmdb": "10"}}}</c>。
    /// 电影用 TMDB / IMDb；单集用单集自身的 TVDB / TMDB / IMDb。
    /// </summary>
    /// <returns>条目类型不支持或没有可用 id 时为 null。</returns>
    public static Dictionary<string, Dictionary<string, Dictionary<string, string>>>? Body(MediaItem item)
    {
        var (key, providers) = item.Kind switch
        {
            MediaItemKind.Movie => ("movie", new[] { "tmdb", "imdb" }),
            MediaItemKind.Episode => ("episode", new[] { "tvdb", "tmdb", "imdb" }),
            _ => (null, [])
        };
        if (key is null) return null;
        var selected = new Dictionary<string, string>();
        foreach (var provider in providers)
        {
            if (item.ProviderIds.TryGetValue(provider, out var value) && value.Length > 0) selected[provider] = value;
        }
        return selected.Count == 0 ? null : new() { [key] = new() { ["ids"] = selected } };
    }

    /// <summary>播放进度百分比（0–100）；Trakt 在 stop 时进度 ≥ 80% 记为已看。</summary>
    /// <param name="position">当前位置（秒）。</param>
    /// <param name="duration">总时长（秒）；不大于 0 时返回 0。</param>
    public static double Progress(double position, double duration) =>
        duration > 0 ? Math.Clamp(position / duration * 100, 0, 100) : 0;
}
