using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF ExtraBrowserArguments for the Back Room, Breakout, Racing Thoughts Classic, Glassroad and Goon
/// (BackRoomHostService.cs:30,376, CaucusHostService.cs:207, GlassroadHostService.cs:121, GoonHostService.cs:309-312):
/// sound without a click, and Goon's live match clock never throttled behind another window. One constant argument
/// string per profile folder, as WebView2 requires.</summary>
public sealed partial class GameWindowTests
{
    [Theory]
    [InlineData(GameWindow.BackRoomId, "browser_data_avalonia_backroom")]
    [InlineData("breakout", "browser_data_avalonia_backroom")]
    [InlineData(GameWindow.BreakoutDemoId, "browser_data_avalonia_backroom")]
    [InlineData("raceclassic", "browser_data_avalonia_race")]
    [InlineData(GameWindow.GlassroadId, "browser_data_avalonia_glassroad")]
    [InlineData(GameWindow.GoonId, "browser_data_avalonia_goon")]
    public void HostedGamesStartTheirSoundWithoutAClickInTheirOwnProfile(string id, string folder) => Run((_, _) =>
    {
        var w = new GameWindow(GameWindow.Games[id]);
        try
        {
            Assert.Contains("--autoplay-policy=no-user-gesture-required", w.Web.WindowsBrowserArguments);
            Assert.Equal(Path.Combine(CorePaths.UserData, folder), w.Web.WindowsUserDataFolder);
            Assert.Equal(GameWindow.HostedBrowserOptions(id)!.Value.Arguments, w.Web.WindowsBrowserArguments);
        }
        finally { w.Close(); }
    });

    [Fact]
    public void GoonKeepsItsMatchClockRunningBehindOtherWindows() => Run((_, _) =>
    {
        var w = new GameWindow(GameWindow.Games[GameWindow.GoonId]);
        try
        {
            Assert.Equal("--autoplay-policy=no-user-gesture-required --disable-background-timer-throttling --disable-backgrounding-occluded-windows",
                w.Web.WindowsBrowserArguments);
        }
        finally { w.Close(); }
    });

    [Fact]
    public void OneArgumentStringPerHostedProfileFolder()
    {
        var ids = new[] { GameWindow.BackRoomId, "breakout", GameWindow.BreakoutDemoId, "raceclassic", GameWindow.GlassroadId, GameWindow.GoonId };
        foreach (var group in System.Linq.Enumerable.GroupBy(ids, id => GameWindow.HostedBrowserOptions(id)!.Value.Folder))
            Assert.Single(System.Linq.Enumerable.Distinct(System.Linq.Enumerable.Select(group, id => GameWindow.HostedBrowserOptions(id)!.Value.Arguments)));
        Assert.Null(GameWindow.HostedBrowserOptions(GameWindow.PrizeCounterId));
    }
}
