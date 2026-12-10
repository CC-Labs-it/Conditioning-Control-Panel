using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c33 item 2. WPF StudioTabView.xaml.cs:944-947: BuildArtTile returns null when the feature art does
/// not decode, so that row's checked state stays the 38 px strip (no tile, no accent stand-in, no comet); a row whose
/// art decodes swaps to its 56 px tile.</summary>
public sealed class StudioRackArtTileTests
{
    [Fact]
    public Task A_row_whose_art_does_not_load_keeps_its_strip_when_checked()
    {
        StudioTabView.RackArtLoader = _ => null;
        return StudioRackDoorLabelTests.Run((shell, rack) =>
        {
            rack.FocusRackEntry("bubbles");
            Dispatcher.UIThread.RunJobs();
            HeadlessFrame.Publish(shell);
            var (strip, tile, _) = rack.RowStatesFor("bubbles");
            Assert.NotNull(tile);
            Assert.False(tile!.IsVisible);
            Assert.True(strip!.IsVisible);
            Assert.Equal(38, StudioRackDoorLabelTests.Row(rack, "bubbles").Bounds.Height, 0.5);
            Assert.Null(rack.CometFor("bubbles"));
        }, after: () => StudioTabView.RackArtLoader = null);
    }

    [Fact]
    public Task A_row_whose_art_loads_swaps_to_its_tile_when_checked() => StudioRackDoorLabelTests.Run((shell, rack) =>
    {
        rack.FocusRackEntry("bubbles");
        Dispatcher.UIThread.RunJobs();
        HeadlessFrame.Publish(shell);
        var (strip, tile, _) = rack.RowStatesFor("bubbles");
        Assert.True(tile!.IsVisible);
        Assert.False(strip!.IsVisible);
        Assert.Equal(56, StudioRackDoorLabelTests.Row(rack, "bubbles").Bounds.Height, 0.5);
    });
}
