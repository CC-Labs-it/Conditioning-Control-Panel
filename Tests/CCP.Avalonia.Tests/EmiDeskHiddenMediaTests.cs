using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row B75 (CO1): the Emi Desk's picture and video pools took every file under the images and videos
/// folders, the ones the member unticked in the Assets tab included; every other pool passes the hidden-media filter
/// (<c>AssetFolderExclusion.Enabled</c>).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class EmiDeskHiddenMediaTests
{
    [Fact]
    public async System.Threading.Tasks.Task An_unticked_file_never_reaches_the_desks_pools()
    {
        var root = Directory.CreateTempSubdirectory("ccp-emidesk-hidden-").FullName;
        var previous = CorePaths.EffectiveAssetsProvider;
        var s = CoreSettings.Current;
        var (paths, folders) = (s.DisabledAssetPaths.ToList(), s.DisabledAssetFolders.ToList());
        try
        {
            CorePaths.EffectiveAssetsProvider = () => root;
            foreach (var rel in new[] { "images/shown.png", "images/unticked.png", "images/hidden/inside.gif",
                         "videos/shown.mp4", "videos/unticked.mp4", "videos/hidden/inside.webm" })
            {
                var full = Path.Combine(root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "x");
            }
            s.DisabledAssetPaths = new HashSet<string> { "images/unticked.png", "videos/unticked.mp4" };
            s.DisabledAssetFolders = new HashSet<string> { "images/hidden", "videos/hidden" };

            Assert.Equal(new[] { "shown.png" }, EmiGifRain.Images().Select(Path.GetFileName));
            Assert.Equal(new[] { "shown.mp4" }, EmiOffers.Videos().Select(Path.GetFileName));
            for (var i = 0; i < 20; i++)
            {
                Assert.All(EmiOffers.RandomImages(4), f => Assert.Equal("shown.png", Path.GetFileName(f)));
                Assert.Equal("shown.mp4", Path.GetFileName(EmiOffers.RandomVideo()));
            }

            s.DisabledAssetPaths = new HashSet<string> { "images/shown.png", "videos/shown.mp4", "images/unticked.png", "videos/unticked.mp4" };
            Assert.Empty(EmiGifRain.Images());
            Assert.False(EmiOffers.HasVideos());
            Assert.Null(EmiOffers.RandomVideo());
            var cache = new EmiDeskMedia();
            Assert.True(cache.Current);
            Assert.Equal((false, false), await cache.Available());
            Assert.Same(cache.Available(), cache.Available());
            Assert.Empty(await cache.Images());
            Assert.Empty(await cache.Videos());
            s.DisabledAssetPaths.Remove("images/shown.png");
            Assert.False(cache.Current);
            var fresh = new EmiDeskMedia();
            Assert.Equal((true, false), await fresh.Available());
            Assert.Equal("shown.png", Path.GetFileName(Assert.Single(await fresh.Images())));
            Assert.Same(fresh.Images(), fresh.Images());
            s.DisabledAssetFolders.Add("videos");
            Assert.False(fresh.Current);
        }
        finally
        {
            s.DisabledAssetPaths = new HashSet<string>(paths);
            s.DisabledAssetFolders = new HashSet<string>(folders);
            CorePaths.EffectiveAssetsProvider = previous;
            Directory.Delete(root, true);
        }
    }

    // Every folder walk under EmiDesk/ names the filter. The one allowed exception is the empty-library probe
    // (EmiOffers.LibraryIsEmpty), which only asks whether any file exists and shows none.
    [Fact]
    public void Every_folder_walk_under_the_desk_names_the_hidden_media_filter()
    {
        var allowed = new HashSet<string>
        {
            "EmiOffers.cs: return Directory.Exists(dir) && Directory.EnumerateFiles(dir, \"*\", SearchOption.AllDirectories)",
        };
        var dir = Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Windows", "EmiDesk");
        var walks = 0;
        foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (!new[] { "Directory.EnumerateFiles", "Directory.GetFiles", "EnumerateFileSystemEntries", "GetFileSystemEntries" }
                    .Any(line.Contains)) continue;
            walks++;
            if (allowed.Contains(Path.GetFileName(file) + ": " + line)) continue;
            if (Path.GetFileName(file) == "EmiDeskMedia.cs")
            {
                var source = File.ReadAllText(file);
                Assert.Contains("AssetFolderExclusion.EnabledPredicate", source);
                Assert.Contains(".Where(enabled).Take(limit)", source);
                continue;
            }
            Assert.True(line.Contains("AssetFolderExclusion.Enabled", StringComparison.Ordinal),
                $"{Path.GetFileName(file)} walks a folder without the hidden-media filter: {line}");
        }
        Assert.True(walks >= 2);
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
