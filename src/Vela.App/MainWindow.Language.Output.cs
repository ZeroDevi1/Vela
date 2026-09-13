using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class MainWindow
{
    private static readonly string[] OutputLanguageKeys = ["DetailPeopleHeading", "DetailOverviewHeading", "DetailMediaInfoHeading", "DetailChaptersHeading", "OutputOptions", "OutputBitrateLimit", "OutputOriginal", "OutputCompatibleVideo", "OutputCompatibleHint", "OutputMode", "OutputAuto", "OutputSdr", "OutputHdr", "OutputToneMapping", "OutputLevels", "OutputRangeAuto", "OutputRangeFull", "OutputRangeLimited", "OutputRangeHint", "OutputSave", "OutputPersistenceHint", "OutputHdrHint", "OutputSaved", "OutputSavedHint"];

    private void ApplyOutputLanguage(IReadOnlyDictionary<string, string> text)
    {
        DetailPeopleHeading.Text = text["DetailPeopleHeading"];
        AutomationProperties.SetName(DetailPeople, text["DetailPeopleHeading"]);
        DetailOverviewSection.Header = text["DetailOverviewHeading"];
        DetailMediaInfoSection.Header = text["DetailMediaInfoHeading"];
        DetailChaptersSection.Header = text["DetailChaptersHeading"];
        VideoOutputOptions.Header = text["OutputOptions"];
        VideoBitrateChoice.Header = text["OutputBitrateLimit"];
        ((ComboBoxItem)VideoBitrateChoice.Items[0]).Content = text["OutputOriginal"];
        CompatibleVideoChoice.Content = text["OutputCompatibleVideo"];
        ToolTipService.SetToolTip(CompatibleVideoChoice, text["OutputCompatibleHint"]);
        OutputModeChoice.Header = text["OutputMode"];
        OutputAutoItem.Content = text["OutputAuto"];
        OutputSdrItem.Content = text["OutputSdr"];
        OutputHdrItem.Content = text["OutputHdr"];
        ToneMappingChoice.Header = text["OutputToneMapping"];
        OutputLevelsChoice.Header = text["OutputLevels"];
        foreach (var item in OutputLevelsChoice.Items.OfType<ComboBoxItem>())
            item.Content = text[(item.Tag as string) switch
            {
                "full" => "OutputRangeFull", "limited" => "OutputRangeLimited", _ => "OutputRangeAuto"
            }];
        OutputRangeHint.Text = text["OutputRangeHint"];
        SaveOutputDefaultsButton.Content = text["OutputSave"];
        OutputPersistenceHint.Text = text["OutputPersistenceHint"];
        OutputHdrHint.Text = text["OutputHdrHint"];
        DetailPreviousChildren.Content = text["PreviousPage"];
        DetailNextChildren.Content = text["NextPage"];
        foreach (var button in new[] { DetailChildrenPrevious, DetailPeoplePrevious, DetailRelatedPrevious })
            SetHomeButtonLabel(button, text["HomePrevious"]);
        foreach (var button in new[] { DetailChildrenNext, DetailPeopleNext, DetailRelatedNext })
            SetHomeButtonLabel(button, text["HomeNext"]);
    }
}
