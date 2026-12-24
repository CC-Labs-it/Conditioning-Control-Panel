using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The picked rack row is a 56 px tile with the module's own scene in it (owner 2026-12-24), on every
/// module, lit only while the feature is on.</summary>
public sealed class StudioRackArtTileTests
{
    [Fact]
    public Task Every_row_swaps_to_a_tile_with_its_scene_when_picked() => StudioRackDoorLabelTests.Run((shell, rack) =>
    {
        var s = CoreSettings.Current;
        bool was = s.BubblesEnabled;
        try
        {
            foreach (var row in rack.GetVisualDescendants().OfType<RadioButton>().Where(r => r.Tag is string).ToList())
            {
                var key = (string)row.Tag!;
                rack.FocusRackEntry(key);
                Dispatcher.UIThread.RunJobs();
                HeadlessFrame.Publish(shell);
                var (strip, tile, _) = rack.RowStatesFor(key);
                Assert.True(tile!.IsVisible, key);
                Assert.False(strip!.IsVisible, key);
                Assert.Equal(56, row.Bounds.Height, 0.5);
                Assert.Equal(key, tile.Children.OfType<FeatureScene>().Single().Key);
            }
            rack.FocusRackEntry("bubbles");
            var scene = rack.RowStatesFor("bubbles").Tile!.Children.OfType<FeatureScene>().Single();
            foreach (bool on in new[] { true, false })
            {
                s.BubblesEnabled = on;
                Dispatcher.UIThread.RunJobs();
                HeadlessFrame.Publish(shell);
                Assert.Equal(on, scene.Lit);
            }
        }
        finally { s.BubblesEnabled = was; }
    });
}
