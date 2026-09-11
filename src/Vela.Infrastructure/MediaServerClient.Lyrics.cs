using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>读取固定服务器的音频歌词；404 与源应用一致表示无歌词，其余协议及网络错误向调用方传播。</summary>
    /// <param name="itemId">当前音频条目的非空 ID，安全编码为单个路径段。</param>
    /// <param name="token">播放窗口关闭时取消读取。</param>
    /// <returns>保留纯文本和同步信息的歌词；成功的空数组表示无歌词。</returns>
    public async Task<MediaLyrics> GetLyricsAsync(string itemId, CancellationToken token)
    {
        try
        {
            // 共用认证连接和有限响应缓冲，不把访问令牌放入歌词 URL。
            using var json = await SendAsync(HttpMethod.Get, $"Audio/{Segment(itemId)}/Lyrics", null, token);
            if (!json.RootElement.TryGetProperty("Lyrics", out var rows) || rows.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("歌词响应缺少行数组。");
            var lines = new List<LyricLine>();
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("Text", out var text) || text.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("歌词行缺少文本。");
                long? start = null;
                if (row.TryGetProperty("Start", out var value) && value.ValueKind != JsonValueKind.Null)
                {
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var ticks))
                        throw new InvalidDataException("歌词时间戳格式无效。");
                    start = ticks;
                }
                lines.Add(new(text.GetString()!, start));
            }
            return new MediaLyrics(lines);
        }
        catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // 此端点用 404 表示未提供歌词；权限拒绝和服务故障仍按错误处理。
            return new MediaLyrics([]);
        }
    }
}
