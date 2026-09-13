using System.Globalization;
using Vela.Infrastructure;

namespace Vela.App;

/// <summary>已完整加载的一组界面资源快照；窗口共享文字和格式文化，不读取设置或持有主窗口。</summary>
public sealed class UiText(IReadOnlyDictionary<string, string> values, UiLanguage language)
{
    private readonly CultureInfo _culture = CultureInfo.GetCultureInfo(language == UiLanguage.English ? "en-US" : "zh-CN");
    public string Text(string key) => values[key];
    public string Format(string key, params object[] arguments) => string.Format(_culture, Text(key), arguments);
}
