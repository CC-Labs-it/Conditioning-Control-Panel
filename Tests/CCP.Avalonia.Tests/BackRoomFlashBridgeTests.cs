using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel.Avalonia.Views.BackRoom;
using ConditioningControlPanel.Services.BackRoom;
using Xunit;

namespace CCP.Avalonia.Tests;

public class BackRoomFlashBridgeTests
{
    [Fact]
    public void PulseHeroAndTeardownUseTheSuppliedSurfaces()
    {
        // A drawable extension: the bridge only opens pictures (WPF BackRoomFxServices.cs:183).
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gif");
        File.WriteAllBytes(file, []);
        try
        {
            int duration = 0, stopped = 0, closed = 0, shown = 0;
            double opacity = 0;
            Action? pending = null;
            long now = 100;
            var bridge = new BackRoomFlashBridge((ms, alpha) => { duration = ms; opacity = alpha; },
                (path, ms, alpha, still, callback) => { Assert.Equal(file, path); Assert.Equal(4000, ms); Assert.Equal(.3, alpha); Assert.False(still); pending = callback; },
                () => { stopped++; pending = null; }, () => closed++, () => false, () => now,
                Path.GetDirectoryName(file)!, Path.GetDirectoryName(file)!);
            bridge.GlitchWash(350, .4);
            Assert.Equal(350, duration); Assert.Equal(.4, opacity);
            var gif = new BackRoomGif("key", "https://ccp.assets/" + Path.GetFileName(file), 0, 0, "local");
            bridge.GifFull(gif, 4000, .3, () => shown++);
            Assert.NotNull(pending); Assert.Equal(0, shown);
            pending!(); Assert.Equal(1, shown);
            bridge.GifFull(gif, 4000, .3, () => shown++);
            bridge.StopAll(); Assert.Null(pending); Assert.Equal(1, stopped); Assert.Equal(1, closed);
            bridge.StopAll(); Assert.Equal(1, closed);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void LoopbackDealsUseOnlyTheRoomServerAndAllowedPaths()
    {
        var paths = new System.Collections.Generic.List<string>();
        var bridge = new BackRoomFlashBridge((_, _) => { }, (path, _, _, _, _) => paths.Add(path),
            () => { }, () => { }, () => false, () => 0, "/unused", "/unused", 12345,
            path => path);
        foreach (var url in new[] { "http://127.0.0.1:12345/ccp.assets/a.gif",
            "http://127.0.0.1:12345/backroom/fallback.webp?ccp_t=token",
            "http://127.0.0.1:12346/ccp.assets/a.gif", "http://127.0.0.1:12345/private/a.gif",
            "http://example.com:12345/ccp.assets/a.gif" })
            bridge.GifFull(new BackRoomGif("g0", url, 0, 0, ""), 100, .2, () => { });
        Assert.Equal(new[] { "/ccp.assets/a.gif", "/backroom/fallback.webp" }, paths);
    }

    [Fact]
    public void RefusesRemoteAndEscapingPathsAndPreservesChaosWash()
    {
        var parent = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // Real drawable files, so only the host and traversal guards in LocalFile can refuse them.
            var root = Path.Combine(parent, "root");
            Directory.CreateDirectory(root);
            File.WriteAllBytes(Path.Combine(root, "a.gif"), new byte[16]);
            File.WriteAllBytes(Path.Combine(parent, "outside.gif"), new byte[16]);
            int heroes = 0, closed = 0;
            var bridge = new BackRoomFlashBridge((_, _) => { }, (_, _, _, _, _) => heroes++, () => { }, () => closed++,
                () => true, () => 100, root, root);
            foreach (var url in new[] { "https://example.com/a.gif", "file:///tmp/a.gif", "https://ccp.assets/%2e%2e%2foutside.gif" })
                bridge.GifFull(new BackRoomGif("k", url, 0, 0, ""), 100, .2, () => { });
            bridge.GlitchWash(100, .2); bridge.StopAll();
            Assert.Equal(0, heroes); Assert.Equal(0, closed);
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void StandInSkipsAnImageThePlayerUnticked()
    {
        var root = Path.Combine(Path.GetTempPath(), "assets");
        var off = Path.Combine(root, "images", "off", "a.gif");
        var on = Path.Combine(root, "images", "b.gif");
        var s = new ConditioningControlPanel.Models.AppSettings();
        s.DisabledAssetFolders.Add("images/off");
        Assert.Equal(new[] { on }, BackRoomFlashBridge.OwnImages(new List<string> { off, on }, root, s));
    }

    [Fact]
    public void DealtClipTakesAnOwnAnimatedFileElseTheBundledLoop()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var clip = Path.Combine(dir, "clip.mp4");
            File.WriteAllBytes(clip, new byte[64]);
            var still = Path.Combine(dir, "still.gif");
            File.WriteAllBytes(still, new byte[16]);
            var own = Path.Combine(dir, "own.gif");
            File.WriteAllBytes(own, "GIF89a\u0001\0\u0001\0"u8.ToArray());
            var loop = Path.Combine(dir, "backroom", "stations", "slot", "fallback", "gif3.webp");
            Directory.CreateDirectory(Path.GetDirectoryName(loop)!);
            File.WriteAllBytes(loop, new byte[16]);
            var gif = new BackRoomGif("g7", "https://ccp.assets/clip.mp4", 0, 0, "remote");

            string? shown = null;
            IReadOnlyList<string> library = new[] { still, own };
            var bridge = new BackRoomFlashBridge((_, _) => { }, (path, _, _, _, _) => shown = path, () => { }, () => { },
                () => false, () => 0, dir, dir, library: () => library);
            bridge.GifFull(gif, 100, .5, () => { });
            Assert.Equal(own, shown);

            library = new[] { still };
            bridge.GifFull(gif, 100, .5, () => { });
            Assert.Equal(loop, shown);

            Assert.True(BackRoomFlashBridge.IsDrawablePicture("https://ccp.assets/a.WEBP"));
            Assert.False(BackRoomFlashBridge.IsDrawablePicture("https://ccp.assets/a.webm"));
            Assert.Null(BackRoomFlashBridge.StandInFor("g1", new[] { still }, dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}
