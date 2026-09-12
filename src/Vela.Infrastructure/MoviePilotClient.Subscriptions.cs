using System.Globalization;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MoviePilotClient
{
    private static SubscriptionRecord ReadSubscription(JsonElement row)
    {
        var id = Number(row, "id");
        if (id is not > 0) throw new InvalidDataException("MoviePilot 订阅缺少有效记录 ID。");
        var tmdb = Number(row, "tmdbid"); var bangumi = Number(row, "bangumiid");
        var season = Number(row, "season"); var total = Number(row, "total_episode");
        return new(id.Value, Text(row, "name"), Text(row, "type"), Text(row, "year"), season is >= 0 ? season : null,
            tmdb is > 0 ? tmdb : null, Text(row, "doubanid"), bangumi is > 0 ? bangumi : null, Text(row, "state"),
            Text(row, "date"), Text(row, "last_update"), total is > 0 ? total : null, Text(row, "episode_group"));
    }
    private static string Text(JsonElement row, string property)
    {
        if (!row.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null) return "";
        if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? "";
        if (value.ValueKind == JsonValueKind.Number) return value.GetRawText();
        throw new InvalidDataException("MoviePilot 订阅文本字段无效。");
    }
    private static int? Number(JsonElement row, string property)
    {
        var text = Text(row, property);
        if (text.Length == 0) return null;
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : throw new InvalidDataException("MoviePilot 订阅数值字段无效。");
    }
}
