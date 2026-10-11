using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Vela.App;

/// <summary>标签根页面的占位：W3 起由各浏览页面替换。只显示标签名，不请求数据。</summary>
public sealed partial class TabPlaceholderPage : Page
{
    public TabPlaceholderPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not PageContext context) return;
        Icon.Glyph = context.Tab.Glyph();
        TitleText.Text = context.Tab.Title();
    }
}
