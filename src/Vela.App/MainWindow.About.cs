using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class MainWindow
{
    private void PrivacyNoticeExpanding(Expander sender, ExpanderExpandingEventArgs args)
        => LoadAboutDocument(PrivacyNoticeText, "Vela.App.Privacy.Windows.zh-CN.txt", "Windows 数据与隐私说明");

    private void UpstreamLicenseExpanding(Expander sender, ExpanderExpandingEventArgs args)
        => LoadAboutDocument(UpstreamLicenseText, "Vela.App.UpstreamLicense.txt", "原项目许可全文");

    private static void LoadAboutDocument(TextBlock target, string resource, string title)
    {
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidDataException("缺少关于文档资源。");
            using var reader = new StreamReader(stream);
            target.Text = reader.ReadToEnd();
        }
        catch { target.Text = $"无法读取{title}，请检查应用文件是否完整。"; }
    }

    private async void AboutLinkClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not HyperlinkButton { Tag: string key } button || AboutDestination(key) is not { } destination) return;
        button.IsEnabled = false;
        AboutLinkStatus.IsOpen = false;
        try
        {
            // 仅打开固定目标；邮件不预填诊断数据，也不自动发送。
            if (!await Windows.System.Launcher.LaunchUriAsync(destination))
                throw new InvalidOperationException("没有可用的关联应用。");
        }
        catch
        {
            AboutLinkStatus.Message = key == "contact" ? "无法打开邮件应用，请检查 Windows 默认邮件设置。联系地址：ZeroDevi10503@gmail.com"
                : "无法打开链接，请检查 Windows 默认浏览器设置。";
            AboutLinkStatus.IsOpen = true;
        }
        finally { button.IsEnabled = true; }
    }

    // Windows 地址来自当前仓库 remote；原项目入口保留 Android AboutScreen 的归属。
    private static Uri? AboutDestination(string key) => key switch
    {
        "source" => new("https://github.com/ZeroDevi1/Vela-for-Windows"),
        "tmdb" => new("https://www.themoviedb.org"),
        "feedback" => new("https://github.com/ZeroDevi1/Vela-for-Windows/issues"),
        "upstream" => new("https://github.com/ZeroDevi1/Vela"),
        "privacy" => new("https://github.com/ZeroDevi1/Vela/blob/main/PRIVACY"),
        "license" => new("https://github.com/ZeroDevi1/Vela/blob/main/LICENSE"),
        "contact" => new("mailto:ZeroDevi10503@gmail.com"),
        "coffee" => new("https://www.buymeacoffee.com/ZeroDevi1"),
        "patreon" => new("https://www.patreon.com/c/sureshs/membership"),
        _ => null
    };
}
