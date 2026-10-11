using Microsoft.UI.Xaml;

namespace Vela.App;

/// <summary>主窗口外壳；导航与页面在 W2 接入，当前只承载空内容区。</summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
    }
}
