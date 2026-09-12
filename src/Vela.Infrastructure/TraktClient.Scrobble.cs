using System.Globalization;
using Vela.Domain;

namespace Vela.Infrastructure;

public enum TraktScrobbleAction { Start, Pause, Stop }
public enum TraktScrobbleResult { Started, Paused, Scrobbled, Duplicate, BelowThreshold }

/// <summary>只接受当前电影或单集自身的编号，不使用父剧集编号或标题猜测身份。</summary>
public sealed class TraktScrobbleMedia
{
    internal string Kind { get; }
    internal IReadOnlyDictionary<string, object> Ids { get; }
    private TraktScrobbleMedia(string kind, Dictionary<string, object> ids) { Kind = kind; Ids = ids; }
    public static TraktScrobbleMedia? FromItem(MediaItem item)
    {
        if (item.Type is not ("Movie" or "Episode")) return null;
        var ids = new Dictionary<string, object>();
        foreach (var pair in item.Metadata.ProviderIds)
        {
            var key = pair.Key.ToLowerInvariant();
            if (key is "tmdb" or "tvdb" or "trakt" && long.TryParse(pair.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0) ids[key] = id;
            if (key == "imdb" && pair.Value.Length is >= 3 and <= 20 && pair.Value.StartsWith("tt", StringComparison.Ordinal) && pair.Value.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0) ids[key] = pair.Value;
        }
        return ids.Count == 0 ? null : new(item.Type == "Movie" ? "movie" : "episode", ids);
    }
}

public sealed partial class TraktClient
{
    /// <summary>执行一次写入；Stop 的 409 和低于 1% 时的 422 是明确拒绝，其他失败不合成成功。</summary>
    public async Task<TraktScrobbleResult> ScrobbleAsync(TraktTokens tokens, TraktScrobbleMedia media, TraktScrobbleAction action, double progress, CancellationToken token)
    {
        if (!Enum.IsDefined(action) || !double.IsFinite(progress) || progress is < 0 or > 100) throw new ArgumentException("Trakt 上报进度无效。");
        var payload = new Dictionary<string, object> { [media.Kind] = new { ids = media.Ids }, ["progress"] = progress };
        using var response = await SendAsync("https://api.trakt.tv/scrobble/" + action.ToString().ToLowerInvariant(), payload, tokens.AccessToken, token);
        if (action == TraktScrobbleAction.Stop && (int)response.StatusCode == 409) return TraktScrobbleResult.Duplicate;
        if (action == TraktScrobbleAction.Stop && progress < 1 && (int)response.StatusCode == 422) return TraktScrobbleResult.BelowThreshold;
        EnsureSuccess(response); using var json = await ReadAsync(response, token);
        return Required(json.RootElement, "action") switch
        {
            "start" when action == TraktScrobbleAction.Start => TraktScrobbleResult.Started,
            "pause" when action is TraktScrobbleAction.Pause or TraktScrobbleAction.Stop => TraktScrobbleResult.Paused,
            "scrobble" when action == TraktScrobbleAction.Stop => TraktScrobbleResult.Scrobbled,
            _ => throw new InvalidDataException("Trakt 上报响应与操作不一致。")
        };
    }
}
