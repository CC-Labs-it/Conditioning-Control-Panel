using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services.Arcademy;
using Xunit;

namespace CCP.Core.Tests;

public class ArcademyLocalAssetsTests
{
    // WPF ArcademyHostService.cs:1617-1666: active images only, an animated WebP moves to gifs with the "#.gif" hint.
    [Fact]
    public void ManifestIncludesOnlyActiveImagesAndMarksAnimatedWebp()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        try
        {
            var dir = Path.Combine(root, "images");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "a b.gif"), "");
            File.WriteAllText(Path.Combine(dir, "disabled.png"), "");
            File.WriteAllText(Path.Combine(dir, "still.webp"), "");
            File.WriteAllText(Path.Combine(dir, "other.txt"), "");
            var header = new byte[21];
            System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(header, 0);
            System.Text.Encoding.ASCII.GetBytes("WEBPVP8X").CopyTo(header, 8);
            header[20] = 2;
            File.WriteAllBytes(Path.Combine(dir, "animated.webp"), header);
            var result = ArcademyLocalAssets.Build(root, new[] { "images/disabled.png" }, rel => "head:" + rel);
            Assert.Equal(new[] { "head:images/a b.gif", "head:images/animated.webp#.gif" }, result["gifs"]!.Values<string>().OrderBy(x => x, StringComparer.Ordinal));
            Assert.Equal(new[] { "head:images/still.webp" }, result["stills"]!.Values<string>());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void IsAnimatedWebpFileCachesByLengthAndLastWriteTicks()
    {
        var dir = Directory.CreateTempSubdirectory("arc-probe-cache-").FullName;
        try
        {
            ArcademyLocalAssets.ResetWebpProbeCacheForTests();
            var still = Path.Combine(dir, "clip.webp");
            var header = new byte[21];
            System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(header, 0);
            System.Text.Encoding.ASCII.GetBytes("WEBPVP8X").CopyTo(header, 8);
            File.WriteAllBytes(still, header);

            Assert.False(ArcademyLocalAssets.IsAnimatedWebpFile(still));
            Assert.Equal(1, ArcademyLocalAssets.WebpHeaderReadsForTests);
            Assert.False(ArcademyLocalAssets.IsAnimatedWebpFile(still));
            Assert.Equal(1, ArcademyLocalAssets.WebpHeaderReadsForTests);

            // Updating the file (new length and/or write ticks) invalidates the cached verdict.
            var animated = new byte[24];
            header.CopyTo(animated, 0);
            animated[20] = 2;
            File.WriteAllBytes(still, animated);
            Assert.True(ArcademyLocalAssets.IsAnimatedWebpFile(still));
            Assert.Equal(2, ArcademyLocalAssets.WebpHeaderReadsForTests);
        }
        finally
        {
            ArcademyLocalAssets.ResetWebpProbeCacheForTests();
            Directory.Delete(dir, true);
        }
    }
}
