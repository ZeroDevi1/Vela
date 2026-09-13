using Microsoft.UI.Xaml.Controls;
namespace Vela.App;
public sealed partial class MainWindow
{
    private static readonly string[] NavigationLanguageKeys = ["NavHome", "NavDiscover", "NavSubscriptions", "NavDownloads", "NavFavorites", "NavAggregate", "NavLibraries", "NavServers", "AddServer", "ConnectMediaServer", "CancelRequest", "AccountName", "AccountNameHint", "ServerType", "ServerAddress", "ServerAddressHint", "LoginMethod", "Username", "Password", "Required", "Optional", "QuickConnectHint", "PrivateAccount", "SignIn", "PairCode", "PairWait", "PairAuthorized", "ConnectionEmpty", "ConnectionChoose", "Cancel", "UsernamePassword", "QuickConnectCodeLabel"];
    private void ApplyNavigationLanguage(IReadOnlyDictionary<string, string> text)
    {
        HomeNav.Content = text["NavHome"];
        DiscoverNav.Content = text["NavDiscover"];
        SubscriptionsNav.Content = text["NavSubscriptions"];
        DownloadsNav.Content = text["NavDownloads"];
        FavoritesNav.Content = text["NavFavorites"];
        AggregateNav.Content = text["NavAggregate"];
        MediaLibrariesNav.Content = text["NavLibraries"];
        ServersNavHeader.Content = text["NavServers"];
        AddServerCaption.Text = text["AddServer"];
        ConnectionTitle.Text = text["ConnectMediaServer"];
        CancelButton.Content = text["CancelRequest"];
        AccountNote.Header = text["AccountName"];
        AccountNote.PlaceholderText = text["AccountNameHint"];
        ServerType.Header = text["ServerType"];
        ServerAddress.Header = text["ServerAddress"];
        ServerAddressHint.Text = text["ServerAddressHint"];
        LoginMethod.Header = text["LoginMethod"];
        Username.Header = text["Username"];
        Password.Header = text["Password"];
        Username.PlaceholderText = text["Required"];
        Password.PlaceholderText = text["Optional"];
        QuickConnectHint.Text = text["QuickConnectHint"];
        PrivateAccount.Content = text["PrivateAccount"];
        ConnectionAddServerButton.Content = text["AddServer"];
        ConnectionHint.Text = text[_accountNodes.Count == 0 ? "ConnectionEmpty" : "ConnectionChoose"];
        LoginDialog.Title = text["AddServer"];
        LoginDialog.CloseButtonText = text["Cancel"];
        LoginDialog.PrimaryButtonText = text[LoginMethod.SelectedIndex == 1 ? "PairCode" : "SignIn"];
        ((ComboBoxItem)LoginMethod.Items[0]).Content = text["UsernamePassword"];
        if (LibraryView.SettingsItem is NavigationViewItem settings) settings.Content = text["Settings"];
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(QuickConnectCode, text["QuickConnectCodeLabel"]);
    }
}