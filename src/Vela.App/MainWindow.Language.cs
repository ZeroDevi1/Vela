using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private UiText? _interfaceText;

    // 初始化事件可能早于资源加载；此时保留 XAML 对应原文，加载后不掩盖缺键。
    private string InterfaceText(string key, string initialText) => _interfaceText is null ? initialText : _interfaceText.Text(key);

    private string FormatInterfaceText(string key, string initialText, params object[] arguments)
        => string.Format(System.Globalization.CultureInfo.GetCultureInfo(_preferences.Language == UiLanguage.English ? "en-US" : "zh-CN"), InterfaceText(key, initialText), arguments);

    private void ApplyInterfaceLanguage()
    {
        try
        {
            var manager = new ResourceManager(Path.Combine(AppContext.BaseDirectory, "Vela.App.pri"));
            var context = manager.CreateResourceContext();
            context.QualifierValues["Language"] = _preferences.Language == UiLanguage.English ? "en-US" : "zh-Hans";
            var resources = manager.MainResourceMap.GetSubtree("Resources");
            // 先完整读取，避免缺失资源时只更新半个设置页。
            var keys = new[] { "Settings", "General", "Services", "About", "Language", "Coverage", "ApplicationTheme", "ThemeSystem", "ThemeDark", "ThemeLight", "Featured", "On", "Off" };
            var text = keys.Concat(SettingsDetailKeys).Concat(NavigationLanguageKeys).Concat(BrowseLanguageKeys).Concat(QueryLanguageKeys).Concat(HomeLanguageKeys).Concat(SearchFailureLanguageKeys).Concat(DetailLanguageKeys).Concat(DetailMetadataLanguageKeys).Concat(OutputLanguageKeys).Concat(EpisodeLanguageKeys).Concat(ContainerLanguageKeys).Concat(LibraryLanguageKeys).Concat(AccountLanguageKeys).Concat(OperationLanguageKeys).Concat(RouteLanguageKeys).Concat(DownloadLanguageKeys).Concat(BatchLanguageKeys).Concat(DownloadWindowLanguageKeys).Concat(DownloadNoticeLanguageKeys).ToDictionary(key => key, key => resources.GetValue(key, context).ValueAsString);
            _interfaceText = new UiText(text, _preferences.Language);
            SettingsHeading.Text = text["Settings"];
            GeneralSettingsHeading.Text = text["General"];
            ServicesSettingsHeading.Text = text["Services"];
            AboutSettingsHeading.Text = text["About"];
            LanguageChoice.Header = text["Language"];
            LanguageCoverage.Text = text["Coverage"];
            ThemeChoice.Header = text["ApplicationTheme"];
            ((ComboBoxItem)ThemeChoice.Items[0]).Content = text["ThemeSystem"];
            ((ComboBoxItem)ThemeChoice.Items[1]).Content = text["ThemeDark"];
            ((ComboBoxItem)ThemeChoice.Items[2]).Content = text["ThemeLight"];
            FeaturedToggle.Header = text["Featured"];
            FeaturedToggle.OnContent = text["On"]; FeaturedToggle.OffContent = text["Off"];
            ApplySettingsDetails(text);
            ApplyNavigationLanguage(text);
            PreviousPage.Content = text["PreviousPage"];
            NextPage.Content = text["NextPage"];
            ApplyQueryLanguage(text);
            ApplyHomeLanguage(text);
            ApplyDetailLanguage(text);
            ApplyOutputLanguage(text);
            ApplyEpisodeLanguage(text);
            ApplyAccountLanguage();
            _downloadWindow?.ApplyLanguage(_interfaceText);
        }
        catch { LanguageCoverage.Text = "语言资源读取失败，保留当前文字。请检查应用资源文件是否完整。 / Language resources could not be loaded."; }
    }

    private async void LanguageChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingPreferences || !_preferencesLoaded || LanguageChoice.SelectedIndex < 0) return;
        await SavePreferencesAsync(_preferences with { Language = (UiLanguage)LanguageChoice.SelectedIndex });
    }
}
