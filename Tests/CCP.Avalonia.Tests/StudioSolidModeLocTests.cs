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
    [InlineData(false, "ChkSolidMode", "setting_subliminal_solid_mode", "tooltip_subliminal_solid_mode")]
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
                // Readable Rows (WPF 7.4.5): the label is a RowLabel; Subliminal still wears its pre-7.4 TextBlock until its port.
                var text = row.Children[0] switch
                {
                    global::ConditioningControlPanel.Avalonia.Controls.Rows.RowLabel rl => rl.Text,
                    TextBlock tb when !bubblePop => tb.Text,
                    var other => $"unexpected label {other.GetType().Name}",
                };

                Assert.Multiple(
                    () => Assert.Equal(Loc.Get(labelKey), text),
                    () => Assert.Equal(Loc.Get(tooltipKey), ToolTip.GetTip(row) as string));
            }
            finally
            {
                localization.SetLanguage(previousLanguage);
            }
        });
}
