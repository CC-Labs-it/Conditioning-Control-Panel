using ConditioningControlPanel.Avalonia.Views.Games;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    // WPF CaucusHostService.Launch(devTrackPath, openCloud) :129-221: --race-cloud opens the race behind its purchase door and
    // logs every track post; a second call refocuses the live race instead of opening another; no purchase, no window.
    [Fact]
    public void RaceCloudArgOpensTheRaceOnceAndLogsItsTrackPosts() => RunRace("rt.original.03", (launcher, _, _) =>
    {
        launcher.Hide();
        var w = GameWindow.LaunchRaceDev(null, openCloud: false);
        Assert.NotNull(w);
        Assert.False(w!.RaceDevTrackLog);
        w.Close();
        var cloud = GameWindow.LaunchRaceDev(null, openCloud: true)!;
        Assert.True(cloud.RaceDevTrackLog);
        Assert.Equal("raceclassic", cloud.Spec.Id);
        Assert.Same(cloud, GameWindow.LaunchRaceDev("C:/x.mp3", openCloud: false));
        cloud.Close();
    });

    // WPF :157-164: --race-track drives the race against its file and logs every track post; the dev door is the race's
    // own Launch, so its gate (RacingAccess.CanLaunch, the purchase door) is the one --race meets.
    [Fact]
    public void RaceTrackArgOpensTheRaceWithItsDevLog() => RunRace(null, (launcher, _, _) =>
    {
        launcher.Hide();
        var w = GameWindow.LaunchRaceDev("C:/track.mp3", openCloud: false)!;
        Assert.True(w.RaceDevTrackLog);
        Assert.Equal(ConditioningControlPanel.Services.Race.RacingAccess.CanLaunch, GameWindow.IsAnyOpen());
        w.Close();
        Assert.False(GameWindow.IsAnyOpen());
    });
}
