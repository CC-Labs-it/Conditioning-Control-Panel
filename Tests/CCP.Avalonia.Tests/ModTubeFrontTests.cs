using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>A mod tube's front layer (tube_front.png / tube2_front.png) is drawn over the companion, takes no
/// clicks, and stays hidden for every tube that ships none.</summary>
public sealed class ModTubeFrontTests
{
    [Fact]
    public Task A_mods_front_layer_covers_the_companion_and_only_with_its_own_tube() => AvatarTubeArtMirrorTests.Run((main, tube) =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-front-").FullName;
        var before = CoreModArt.OverridePathProvider;
        try
        {
            string Png(string name)
            {
                var path = Path.Combine(dir, name);
                using var art = AvatarTubeArtMirrorTests.MakeArt(100, 100, minCol: 10, maxCol: 70);
                art.Save(path);
                return path;
            }
            string tubePng = Png("tube.png"), tube2 = Png("tube2.png"), front = Png("tube_front.png");
            var layer = tube.FindControl<Image>("ImgTubeFront")!;
            var canvas = (Panel)layer.Parent!;
            Assert.False(layer.IsVisible);   // our own glass has no front half
            Assert.False(layer.IsHitTestVisible);
            Assert.True(canvas.Children.IndexOf(layer) > canvas.Children.IndexOf(tube.FindControl<Border>("AvatarBorder")!));

            CoreModArt.OverridePathProvider = p => p switch
            {
                "tube.png" => tubePng, "tube2.png" => tube2, "tube_front.png" => front, _ => null,
            };
            tube.SetTubeStyle(false);
            Dispatcher.UIThread.RunJobs();
            Assert.True(layer.IsVisible);
            Assert.NotNull(layer.Source);

            tube.SetTubeStyle(true);         // tube2.png ships no front half
            Dispatcher.UIThread.RunJobs();
            Assert.False(layer.IsVisible);

            CoreModArt.OverridePathProvider = p => p == "tube_front.png" ? front : null;   // bars without a tube of its own
            tube.SetTubeStyle(false);
            Dispatcher.UIThread.RunJobs();
            Assert.False(layer.IsVisible);
        }
        finally
        {
            CoreModArt.OverridePathProvider = before;
            try { Directory.Delete(dir, true); } catch { }
        }
    });
}
