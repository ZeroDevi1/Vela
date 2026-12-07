using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Vela.Network;

namespace Vela.App;

/// <summary>主导航标签。</summary>
public enum AppTab { Home, Media, Favorites, Discover, Subscriptions, Downloads, Search, Settings }

public static class AppTabExtensions
{
    public static string Title(this AppTab tab) => tab switch
    {
        AppTab.Home => "首页",
        AppTab.Media => "我的媒体",
        AppTab.Favorites => "收藏",
        AppTab.Discover => "发现",
        AppTab.Subscriptions => "订阅",
        AppTab.Downloads => "下载",
        AppTab.Search => "搜索",
        AppTab.Settings => "设置",
        _ => throw new ArgumentOutOfRangeException(nameof(tab))
    };

    /// <summary>Segoe Fluent Icons 字形。</summary>
    public static string Glyph(this AppTab tab) => tab switch
    {
        AppTab.Home => "",
        AppTab.Media => "",
        AppTab.Favorites => "",
        AppTab.Discover => "",
        AppTab.Subscriptions => "",
        AppTab.Downloads => "",
        AppTab.Search => "",
        AppTab.Settings => "",
        _ => throw new ArgumentOutOfRangeException(nameof(tab))
    };

    /// <summary>内容来自当前服务器的标签：私密服务器未解锁时不创建页面。发现、订阅与聚合搜索不展示私密服务器内容。</summary>
    public static bool RequiresServerAccess(this AppTab tab) => tab is AppTab.Home or AppTab.Media or AppTab.Favorites;
}

/// <summary>
/// 一个标签页的导航栈与前进记录（「前往 → 返回 / 前进」）。前进记录由 <see cref="Frame"/> 维护：
/// 经其他途径进入新页面时自动清空，与浏览器行为一致。每个标签各持有一个实例，切换标签互不影响。
/// </summary>
public sealed class NavigationHistory(Frame frame)
{
    public Frame Frame { get; } = frame;

    public bool CanGoBack => Frame.CanGoBack;
    public bool CanGoForward => Frame.CanGoForward;

    public void Back()
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }

    public void Forward()
    {
        if (Frame.CanGoForward) Frame.GoForward();
    }

    /// <summary>逐级返回到标签的根页面；已在根页面时不做任何事。</summary>
    public void BackToRoot()
    {
        while (Frame.CanGoBack) Frame.GoBack();
    }

    /// <summary>进入一个屏幕。屏幕实例随导航栈条目保留，返回时复用。</summary>
    public void Push(Screen screen, PageContext context)
    {
        screen.Context = context;
        Frame.Navigate(typeof(ScreenPage), screen, new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
    }

    /// <summary>进入新页面。<paramref name="argument"/> 与 <see cref="PageContext"/> 一起交给页面。</summary>
    public void Push<TPage>(PageContext context, object? argument = null) where TPage : Page =>
        Frame.Navigate(typeof(TPage), context with { Argument = argument }, new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
}

/// <summary>页面导航参数：应用级依赖、所在标签的导航记录与页面自己的参数。页面不通过全局单例取服务。</summary>
/// <param name="Argument">页面参数（条目 id 等）；标签根页面为 null。</param>
public sealed record PageContext(AppModel App, NavigationHistory History, AppTab Tab, object? Argument = null);

/// <summary>侧边栏条目右侧的数量：继续观看、媒体库、收藏。单项请求失败时该项为 null（不显示），不影响其他项。</summary>
public sealed record SidebarCounts(int? Resume = null, int? Libraries = null, int? Favorites = null)
{
    public static async Task<SidebarCounts> LoadAsync(MediaServerClient client, CancellationToken cancellationToken)
    {
        static async Task<int?> Try(Func<Task<int>> load)
        {
            try
            {
                return await load();
            }
            catch (ApiException)
            {
                return null;
            }
        }
        var resume = Try(async () => (await client.ResumeAsync(limit: 1, cancellationToken: cancellationToken)).Total);
        var libraries = Try(async () => (await client.UserViewsAsync(cancellationToken)).Count);
        var favorites = Try(async () => (await client.ItemsAsync(
            new ItemQuery { IncludeItemTypes = ["Movie", "Series", "Episode"], Recursive = true, Limit = 1, IsFavorite = true },
            cancellationToken)).Total);
        return new SidebarCounts(await resume, await libraries, await favorites);
    }
}
