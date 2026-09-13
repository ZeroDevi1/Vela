using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class MainWindow
{
    private static readonly string[] HomeLanguageKeys =
    [
        "HomeMyMedia", "HomeResume", "HomeNextUp", "HomeViewAll", "HomeViewDetails", "HomeRefresh",
        "HomePrevious", "HomeNext", "HomePreviousFeatured", "HomeNextFeatured", "HomeLatest",
        "HomeOpenLibrary", "HomeShelfPrevious", "HomeShelfNext", "HomeNoLibraries", "HomeNoResume",
        "HomeNoNextUp", "HomeNoLatest", "HomeHttpError", "HomeNetworkError", "HomeTimeoutError"
    ];

    // 随首页分区清理，只更新缓存控件的文字，不重新请求数据或重建图片。
    private readonly List<Action> _homeLanguageUpdates = [];

    private void RegisterHomeLanguageUpdate(Action update)
    {
        _homeLanguageUpdates.Add(update);
        update();
    }

    private static void SetHomeButtonLabel(Button button, string label)
    {
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
    }

    private void ApplyHomeLanguage(IReadOnlyDictionary<string, string> text)
    {
        HomeLibrariesHeading.Text = text["HomeMyMedia"];
        HomeResumeHeading.Text = text["HomeResume"];
        HomeNextUpHeading.Text = text["HomeNextUp"];
        HomeResumeAllButton.Content = HomeNextUpAllButton.Content = text["HomeViewAll"];
        FeaturedOpenButton.Content = text["HomeViewDetails"];
        AutomationProperties.SetName(HomeLibraries, text["NavLibraries"]);
        AutomationProperties.SetName(HomeResume, text["HomeResume"]);
        AutomationProperties.SetName(HomeNextUp, text["HomeNextUp"]);
        SetHomeButtonLabel(HomeRefreshButton, text["HomeRefresh"]);
        foreach (var button in new[] { HomeLibrariesPrevious, HomeResumePrevious, HomeNextUpPrevious })
            SetHomeButtonLabel(button, text["HomePrevious"]);
        foreach (var button in new[] { HomeLibrariesNext, HomeResumeNext, HomeNextUpNext })
            SetHomeButtonLabel(button, text["HomeNext"]);
        SetHomeButtonLabel(PreviousFeatured, text["HomePreviousFeatured"]);
        SetHomeButtonLabel(NextFeatured, text["HomeNextFeatured"]);
        foreach (var update in _homeLanguageUpdates) update();
    }
}
