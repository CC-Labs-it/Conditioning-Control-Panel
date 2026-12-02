using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class StudioSolidModeLocTests
{
    [Theory]
    [InlineData(true, "ChkSolidMode", "setting_bubble_solid_mode", "tooltip_bubble_solid_mode")]
    [InlineData(true, "ChkTriggers", "setting_trigger_bubbles", "tooltip_trigger_bubbles")]
    [InlineData(false, "ChkSolidMode", "setting_subliminal_solid_mode", "tooltip_subliminal_solid_mode")]
    [InlineData(false, "CmbFont", "label_font", "tooltip_subliminal_font_any_installed")]
    public void Option_row_uses_German_label_and_tooltip(bool bubblePop, string option, string labelKey, string tooltipKey)
        => AvaloniaTestDispatcher.Run(() =>
        {
            SubliminalSilentHintTests.EnsureAvalonia();
            var localization = LocalizationManager.Instance;
            var previousLanguage = localization.CurrentLanguage;
            try
            {
                localization.SetLanguage("de");
                UserControl panel = bubblePop ? new BubblePopFeatureControl() : new SubliminalFeatureControl();
                var row = Assert.IsType<Grid>(panel.FindControl<Control>(option)!.Parent);
                var label = Assert.IsType<TextBlock>(
                    row.Children[0] is StackPanel group ? group.Children[0] : row.Children[0]);

                Assert.Multiple(
                    () => Assert.Equal(Loc.Get(labelKey), label.Text),
                    () => Assert.Equal(Loc.Get(tooltipKey), ToolTip.GetTip(row) as string));
            }
            finally
            {
                localization.SetLanguage(previousLanguage);
            }
        });
}
