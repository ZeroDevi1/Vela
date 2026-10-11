using System.Globalization;
using System.Text.Json;

namespace Vela.Network;

/// <summary>JSON 值的宽松读取：MoviePilot 等服务的同一字段可能是数字或字符串。类型不符时一律为 null。</summary>
internal static class LooseJson
{
    /// <summary>取对象的属性；<paramref name="element"/> 不是对象或没有该属性时为 null。</summary>
    public static JsonElement? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;

    /// <summary>非空字符串原样返回，数字返回其文本；空字符串为 null。</summary>
    public static string? String(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.String => value.Value.GetString() is { Length: > 0 } text ? text : null,
        JsonValueKind.Number => value.Value.GetRawText(),
        _ => null
    };

    /// <summary>数字截断为整数；字符串按十进制整数解析。</summary>
    public static int? Int(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.Number => value.Value.TryGetInt32(out var number) ? number : (int)value.Value.GetDouble(),
        JsonValueKind.String => int.TryParse(value.Value.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
        _ => null
    };

    public static double? Double(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.Number => value.Value.GetDouble(),
        JsonValueKind.String => double.TryParse(value.Value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
        _ => null
    };

    /// <summary>布尔值原样返回；数字非 0 为 true；字符串 <c>true</c> / <c>1</c> 为 true。</summary>
    public static bool? Bool(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => value.Value.GetDouble() != 0,
        JsonValueKind.String => value.Value.GetString()?.ToLowerInvariant() is "true" or "1",
        _ => null
    };

    public static string? String(JsonElement element, string name) => String(Property(element, name));
    public static int? Int(JsonElement element, string name) => Int(Property(element, name));
    public static double? Double(JsonElement element, string name) => Double(Property(element, name));
    public static bool? Bool(JsonElement element, string name) => Bool(Property(element, name));

    /// <summary>解析正文；不是合法 JSON 时为 null。返回的元素不依赖已释放的文档。</summary>
    public static JsonElement? Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            var reader = new Utf8JsonReader(data);
            return JsonElement.ParseValue(ref reader);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>第三方服务（MoviePilot、Seerr）地址的规范化。</summary>
internal static class ServiceUrl
{
    /// <summary>去掉首尾空白、末尾斜杠与 <c>/api/v1</c>；只接受不带账号、查询与片段的 http(s) 地址，否则为 null。</summary>
    public static Uri? Normalize(string raw)
    {
        var value = raw.Trim().TrimEnd('/');
        if (value.EndsWith("/api/v1", StringComparison.Ordinal)) value = value[..^"/api/v1".Length];
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url)) return null;
        var valid = url.Scheme is "http" or "https" && url.Host.Length > 0
            && url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0;
        return valid ? url : null;
    }
}
