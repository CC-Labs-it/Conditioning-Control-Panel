using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane j7 (wave H, 2026-12-09): the Roadmap header and lock overlay placeholders are WPF 7.4.5's
/// keys (QuestsTabView.xaml:686-710: btn_the_empty_doll, label_gateway_phase,
/// label_0_7_steps_completed, label_complete_the_previous_track_to_unlock), and the track text the
/// refresh writes survives a later language change, as a WPF code write does.
/// </summary>
public sealed class QuestsPlaceholderLocTests
{
    [Fact]
    public void PlaceholdersAreWpfsKeysAndTheRefreshCutsThem() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        try
        {
            var view = new QuestsTabView();
            TextBlock T(string n) => view.FindControl<TextBlock>(n)!;
            Assert.Equal(Loc.Get("btn_the_empty_doll"), T("TxtRoadmapTrackName").Text);
            Assert.Equal(Loc.Get("label_gateway_phase"), T("TxtRoadmapTrackSubtitle").Text);
            Assert.Equal(Loc.Get("label_0_7_steps_completed"), T("TxtRoadmapTrackProgress").Text);
            Assert.Equal(Loc.Get("label_complete_the_previous_track_to_unlock"), T("TxtLockReason").Text);

            // The placeholders are live until the refresh writes over them.
            LocalizationManager.Instance.SetLanguage("it");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("label_0_7_steps_completed"), T("TxtRoadmapTrackProgress").Text);
            Assert.Equal(Loc.Get("label_complete_the_previous_track_to_unlock"), T("TxtLockReason").Text);

            view.RefreshRoadmapUI();
            var def = RoadmapTrackDefinition.GetByTrack(RoadmapTrack.EmptyDoll)!;
            Assert.Equal(def.Name, T("TxtRoadmapTrackName").Text);
            var progress = T("TxtRoadmapTrackProgress").Text;
            Assert.EndsWith("steps completed", progress);
            LocalizationManager.Instance.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(def.Name, T("TxtRoadmapTrackName").Text);
            Assert.Equal(def.Subtitle, T("TxtRoadmapTrackSubtitle").Text);
            Assert.Equal(progress, T("TxtRoadmapTrackProgress").Text);
        }
        finally { LocalizationManager.Instance.SetLanguage("en"); }
    });
}
