using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>audit-c23 item 12: WPF's Assets tab shows the Windows shell thumbnail for every file, videos included
/// (MainWindow.Assets.cs:799-807, 921-925); the head decoded a VLC frame on Windows too, so another frame could show.</summary>
public sealed class VideoThumbnailAssetsTests
{
    [Theory]
    [InlineData(true, "shell")]
    [InlineData(false, "vlc")]
    public async Task VideoTilesAskTheShellOnWindowsAndVlcElsewhere(bool windows, string expected)
    {
        var (isWin, shell, portable) = (VideoThumbnail.IsWindows, VideoThumbnail.Shell, VideoThumbnail.Portable);
        var asked = new List<string>();
        try
        {
            VideoThumbnail.IsWindows = () => windows;
            VideoThumbnail.Shell = p => { asked.Add("shell"); return null; };
            VideoThumbnail.Portable = p => { asked.Add("vlc"); return Task.FromResult<Bitmap?>(null); };
            Assert.Null(await VideoThumbnail.LoadForAssetsAsync("C:/media/clip.mp4"));
            Assert.Equal(new[] { expected }, asked);
        }
        finally { (VideoThumbnail.IsWindows, VideoThumbnail.Shell, VideoThumbnail.Portable) = (isWin, shell, portable); }
    }

    [Fact]
    public void TheAssetsTabUsesThePlatformChoice()
    {
        var field = typeof(AssetsTabView).GetField("LoadVideoThumbnail", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Assert.NotNull(field);
        // The initializer names the method; reading it off an instance needs a UI thread, so pin the source instead.
        var src = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CCP.Avalonia", "Views", "Tabs", "AssetsTabView.axaml.cs"));
        Assert.Contains("LoadVideoThumbnail = Platform.VideoThumbnail.LoadForAssetsAsync;", src);
    }

    private static string Root()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir.FullName, "CCP.Avalonia", "Platform"))) dir = dir.Parent;
        return dir!.FullName;
    }
}
