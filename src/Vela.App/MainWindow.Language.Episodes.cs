using Microsoft.UI.Xaml.Automation;

namespace Vela.App;

public sealed partial class MainWindow
{
    private static readonly string[] EpisodeLanguageKeys = ["PartsHeading", "PartsRefresh", "PartsList", "PartsPlay", "PartsRestart", "PartsTitle", "PartsDuration", "PartsUnknownDuration", "PartsPosition", "PartsNoResume", "PartsHttpError", "PartsReadError", "PartsCount", "PartsNone", "PartsChanged", "PartsIdentityChanged", "EpisodeRange", "EpisodeInvalidNumber", "EpisodeNotFound", "EpisodeListChanged", "EpisodeSearch", "EpisodeRanges", "EpisodeNumberHint", "EpisodeLocateNumber", "EpisodeLocate", "EpisodeChildren", "EpisodeList"];
    private void ApplyEpisodeLanguage(IReadOnlyDictionary<string, string> text)
    {
        DetailPartsHeading.Text = text["PartsHeading"];
        DetailPartsRefreshButton.Content = text["PartsRefresh"];
        AutomationProperties.SetName(DetailPartsRows, text["PartsList"]);
        DetailEpisodeSearch.PlaceholderText = text["SearchEpisodes"];
        AutomationProperties.SetName(DetailEpisodeSearch, text["EpisodeSearch"]);
        AutomationProperties.SetName(EpisodeRangeChoice, text["EpisodeRanges"]);
        EpisodeNumberInput.PlaceholderText = text["EpisodeNumberHint"];
        AutomationProperties.SetName(EpisodeNumberInput, text["EpisodeLocateNumber"]);
        EpisodeJumpButton.Content = text["EpisodeLocate"];
        AutomationProperties.SetName(DetailChildren, text["EpisodeChildren"]);
        AutomationProperties.SetName(DetailEpisodes, text["EpisodeList"]);
    }
}