using Microsoft.UI.Xaml;

namespace Vela.App;

/// <summary>主窗口外壳；导航与页面在 W2 接入，当前只承载空内容区。</summary>
public sealed partial class MainWindow : Window
{
    /// <summary>应用级依赖，W2 起由导航外壳下发给各页面。</summary>
    private readonly AppModel _model;

    public MainWindow(AppModel model)
    {
        _model = model;
        InitializeComponent();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
    }
}
