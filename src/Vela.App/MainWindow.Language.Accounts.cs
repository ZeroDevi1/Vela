namespace Vela.App;

public sealed partial class MainWindow
{
    private static readonly string[] AccountLanguageKeys = ["AccountPrivate", "AccountRouteAuto", "AccountRouteFixed", "AccountEdit", "AccountRemoveLocal", "AccountRoutes", "AccountSeerr", "AccountAdministration", "AccountTooltip", "AccountAccessibility", "AccountDisplayName", "AccountSave", "AccountRemoveTitle", "AccountRemoveHint", "AccountRemove"];
    // 回调与账号节点同步清理；切换语言不重建导航、不读取凭据或更换账号。
    private readonly List<Action> _accountLanguageUpdates = [];

    private void ApplyAccountLanguage()
    {
        foreach (var update in _accountLanguageUpdates) update();
    }
}