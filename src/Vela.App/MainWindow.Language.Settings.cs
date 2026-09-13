using Microsoft.UI.Xaml.Controls;
namespace Vela.App;
public sealed partial class MainWindow
{
    private static readonly string[] SettingsDetailKeys = ["ThemeCardTitle", "ThemeCardDescription", "LibraryCardTitle", "LibraryCardDescription", "MoviePilotSettingsLink", "TraktSettingsLink", "AboutAppDescription", "AboutOriginDescription", "AboutSourceLink", "AboutFeedbackLink", "AboutRepositoryAccess", "AboutFeedbackHint", "AboutUpstreamLink", "AboutPrivacySection", "AboutPrivacyLink", "AboutLicenseLink", "AboutLicenseSection", "AboutLicenseHint", "AboutContactLink", "AboutCoffeeLink", "AboutPatreonLink", "Version"];
    private void ApplySettingsDetails(IReadOnlyDictionary<string, string> text)
    {
        ThemeCardTitle.Text = text["ThemeCardTitle"];
        ThemeCardDescription.Text = text["ThemeCardDescription"];
        LibraryCardTitle.Text = text["LibraryCardTitle"];
        LibraryCardDescription.Text = text["LibraryCardDescription"];
        MoviePilotSettingsLink.Content = text["MoviePilotSettingsLink"];
        TraktSettingsLink.Content = text["TraktSettingsLink"];
        AboutAppDescription.Text = text["AboutAppDescription"];
        AboutOriginDescription.Text = text["AboutOriginDescription"];
        AboutSourceLink.Content = text["AboutSourceLink"];
        AboutFeedbackLink.Content = text["AboutFeedbackLink"];
        AboutRepositoryAccess.Text = text["AboutRepositoryAccess"];
        AboutFeedbackHint.Text = text["AboutFeedbackHint"];
        AboutUpstreamLink.Content = text["AboutUpstreamLink"];
        AboutPrivacySection.Header = text["AboutPrivacySection"];
        AboutPrivacyLink.Content = text["AboutPrivacyLink"];
        AboutLicenseLink.Content = text["AboutLicenseLink"];
        AboutLicenseSection.Header = text["AboutLicenseSection"];
        AboutLicenseHint.Text = text["AboutLicenseHint"];
        AboutContactLink.Content = text["AboutContactLink"];
        AboutCoffeeLink.Content = text["AboutCoffeeLink"];
        AboutPatreonLink.Content = text["AboutPatreonLink"];
        AppVersionText.Text = $"{text["Version"]} {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)} · {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}";
    }
}
