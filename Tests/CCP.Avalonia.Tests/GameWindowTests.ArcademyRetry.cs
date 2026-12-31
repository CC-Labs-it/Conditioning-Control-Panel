using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.4.5 doors: the Play wall card (PlayTabView.Cards.cs:63) and the Exclusives card (MainWindow.Exclusives.cs:209)
/// both go through LaunchExclusiveGame -> LauncherCatalogue.TryLaunch (:198-212), which never asks and only logs a throw.
/// The "try again?" handler (MainWindow.Lab.cs:266 BtnStartArcademy_Click) has no caller, so no door asks.</summary>
public sealed partial class GameWindowTests
{
    [Fact]
    public void Arcademy_PanelDoors_NeverAskAfterAFailedBootAndOnlyLogAThrow() => Run((shell, _) =>
    {
        var (oldLaunch, oldBootShow, oldIn) = (PlayTabView.LaunchGame, GameWindow.ShowArcademyBootError, CoreAccount.IsLoggedInProvider);
        var launched = new List<string>();
        var dialogs = 0;
        PlayTabView.LaunchGame = launched.Add;
        GameWindow.ShowArcademyBootError = _ => dialogs++;
        CoreAccount.IsLoggedInProvider = () => true;
        GameWindow.ArcademyBootFailedThisSession = false;
        var w = new GameWindow(GameWindow.ArcademySpec);
        try
        {
            // A page boot-error remembers the failure (WPF BootFailedThisSession) ...
            w.Show();
            w.HandleMessage("{\"type\":\"boot-error\",\"msg\":\"renderer failed\"}");
            Assert.True(GameWindow.ArcademyBootFailedThisSession);
            Assert.Equal(1, dialogs);   // the boot error itself is said once, by the window (WPF :5986-6005)

            // ... and still both panel doors open the Arcademy straight away, with no question.
            shell.LaunchPlayLauncherGame("arcademy");                 // Play wall card
            shell.OpenExclusiveFeature("arcademy");                  // Exclusives card
            Assert.Equal(new[] { "arcademy", "arcademy" }, launched);
            Assert.Equal(1, dialogs);

            // Opening throws: logged only, as TryLaunch does; nothing escapes the click.
            PlayTabView.LaunchGame = _ => throw new InvalidOperationException("no web runtime");
            shell.LaunchPlayLauncherGame("arcademy");
            Assert.Equal(1, dialogs);
        }
        finally
        {
            w.Close();
            (PlayTabView.LaunchGame, GameWindow.ShowArcademyBootError, CoreAccount.IsLoggedInProvider) = (oldLaunch, oldBootShow, oldIn);
            GameWindow.ArcademyBootFailedThisSession = false;
        }
    });

    [Fact]
    public void Arcademy_BootDeadline_RemembersTheFailure() => Run((_, _) =>
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var (oldClock, oldShow) = (GameWindow.ArcademyUtcNow, GameWindow.ShowArcademyBootError);
        GameWindow.ArcademyUtcNow = () => now;
        GameWindow.ShowArcademyBootError = _ => { };
        GameWindow.ArcademyBootFailedThisSession = false;
        var w = new GameWindow(GameWindow.ArcademySpec);
        try
        {
            w.Show();
            Assert.True(w.CheckArcademyBoot(now.AddSeconds(45)));
            Assert.True(GameWindow.ArcademyBootFailedThisSession);
        }
        finally { w.Close(); GameWindow.ArcademyUtcNow = oldClock; GameWindow.ShowArcademyBootError = oldShow; GameWindow.ArcademyBootFailedThisSession = false; }
    });
}
