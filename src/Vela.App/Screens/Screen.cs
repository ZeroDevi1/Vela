using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 一个页面的内容与状态。实例随导航栈条目存在：返回时复用已建好的界面与已加载的数据（不重复请求、保留滚动位置），
/// 条目被移出导航栈后随之回收。只在界面线程使用。
/// </summary>
public abstract class Screen
{
    private UIElement? _view;
    private VelaLayout _builtLayout;

    /// <summary>应用级依赖与所在标签的导航记录；进入导航栈时由 <see cref="NavigationHistory"/> 设置。</summary>
    public PageContext Context { get; internal set; } = null!;

    protected AppModel App => Context.App;
    protected VelaLayout Layout => App.Layout;
    /// <summary>页面左右边距。</summary>
    protected double PageMargin => Layout.PageMargin();
    /// <summary>对话框与菜单的宿主；页面显示后才有值。</summary>
    protected XamlRoot? XamlRoot => (_view as FrameworkElement)?.XamlRoot;

    public abstract string Title { get; }

    /// <summary>
    /// 界面是否延伸到窗口标题栏下方（沉浸式头图）。为 false 时宿主页在顶部留出标题栏高度。
    /// 取值可随状态变化（例如加载完成后才有头图），每次 <see cref="Refresh"/> 后宿主页重新读取。
    /// </summary>
    public virtual bool ExtendsUnderTitleBar => false;

    /// <summary>页面界面；首次访问或版式分档变化后重建。</summary>
    public UIElement View
    {
        get
        {
            if (_view is null || _builtLayout != Layout)
            {
                _builtLayout = Layout;
                _view = Build();
            }
            return _view;
        }
    }

    /// <summary>建立界面。数据尚未加载时显示加载状态，加载完成后由子类调用 <see cref="Refresh"/> 重建。</summary>
    protected abstract UIElement Build();

    /// <summary>每次显示（进入或返回）时调用；首次加载数据放在这里。</summary>
    public virtual void Appeared() { }

    /// <summary>离开页面（前进到别的页面或被移除）时调用；取消进行中的请求。</summary>
    public virtual void Disappeared() { }

    /// <summary>数据变化后重建界面并替换到宿主页。</summary>
    protected void Refresh()
    {
        _view = null;
        Changed?.Invoke();
    }

    /// <summary>界面需要重建时通知宿主页。</summary>
    internal event Action? Changed;

    protected void Open(Screen screen) => Context.History.Push(screen, Context);

    /// <summary>条目卡片的内容与交互，按当前版式取尺寸。</summary>
    private protected Cards Cards => field ??= new Cards(App, Open, () => XamlRoot);

    // 通用界面片段

    /// <summary>可纵向滚动的页面：标题 + 内容，上下留白。</summary>
    protected ScrollViewer Page(params UIElement?[] sections)
    {
        var stack = new StackPanel { Spacing = VelaTheme.SpacingXL, Padding = new Thickness(0, VelaTheme.SpacingL, 0, VelaTheme.SpacingXL) };
        stack.Children.Add(Heading(Title));
        foreach (var section in sections)
        {
            if (section is not null) stack.Children.Add(section);
        }
        return new ScrollViewer { Content = stack };
    }

    protected TextBlock Heading(string text)
    {
        var heading = VelaStyles.SingleLine(text, VelaStyles.Title);
        heading.Margin = new Thickness(PageMargin, 0, PageMargin, 0);
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        return heading;
    }

    protected static UIElement Loading() => new ProgressRing { IsActive = true, Width = 32, Height = 32, Margin = new Thickness(0, 60, 0, 0) };

    /// <summary>空状态或说明：图标 + 标题 + 描述。</summary>
    protected static UIElement Message(string glyph, string title, string? description = null)
    {
        var panel = new StackPanel { Spacing = 8, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(16, 60, 16, 0) };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontSize = 36, Opacity = 0.6 });
        panel.Children.Add(new TextBlock { Text = title, Style = VelaStyles.Subtitle, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
        if (description is not null)
        {
            panel.Children.Add(new TextBlock { Text = description, Style = VelaStyles.BodySecondary, TextAlignment = TextAlignment.Center });
        }
        return panel;
    }

    /// <summary>加载失败的统一展示，带重试。失败不以空列表冒充「没有内容」。</summary>
    protected static UIElement Failure(string message, Action retry)
    {
        var panel = (StackPanel)Message("", "加载失败", message);
        var button = new Button { Content = "重试", HorizontalAlignment = HorizontalAlignment.Center };
        button.Click += (_, _) => retry();
        panel.Children.Add(button);
        return panel;
    }

    /// <summary>页面内的一行警告（单个分区或来源失败）。</summary>
    protected UIElement Warning(string text) => new InfoBar
    {
        Severity = InfoBarSeverity.Warning, IsOpen = true, IsClosable = false, Message = text, Margin = new Thickness(PageMargin, 0, PageMargin, 0)
    };

    /// <summary>执行一次加载并把网络错误转成文字；取消时返回 (null, null)。</summary>
    protected static async Task<(T? Value, string? Error)> TryLoad<T>(Func<Task<T>> load) where T : class
    {
        try
        {
            return (await load(), null);
        }
        catch (ApiException error)
        {
            return (null, error.Message);
        }
        catch (OperationCanceledException)
        {
            return (null, null);
        }
    }
}

/// <summary>承载 <see cref="Screen"/> 的页面：进入时挂上屏幕的界面，离开时摘下（同一棵界面树之后还要挂回来）。</summary>
public sealed partial class ScreenPage : Page
{
    private Screen? _screen;

    public ScreenPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not Screen screen) return;
        _screen = screen;
        screen.Changed += Attach;
        screen.Context.App.LayoutChanged += Attach;
        Attach();
        screen.Appeared();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (_screen is null) return;
        _screen.Changed -= Attach;
        _screen.Context.App.LayoutChanged -= Attach;
        _screen.Disappeared();
        Content = null;
        _screen = null;
    }

    private void Attach()
    {
        if (_screen is null) return;
        var view = _screen.View;
        if (!ReferenceEquals(Content, view)) Content = view;
        Margin = new Thickness(0, _screen.ExtendsUnderTitleBar ? 0 : VelaTheme.TitleBarHeight, 0, 0);
    }
}
