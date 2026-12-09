using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.Lab.cs:266-297 and ArcademyHostService.BootFailedThisSession: the panel's Arcademy door asks
/// "try again?" after the last boot failed, and says so when opening throws.</summary>
public sealed partial class GameWindowTests
{
    [Fact]
    public void Arcademy_PanelDoor_AsksAfterAFailedBootAndReportsAThrow() => Run((shell, _) =>
    {
        var (oldAsk, oldShow, oldLaunch, oldBootShow) = (MainShellWindow.AskArcademyRetry, MainShellWindow.ShowArcademyOpenFailed, PlayTabView.LaunchGame, GameWindow.ShowArcademyBootError);
        var asked = 0; var answer = false;
        var launched = new List<string>();
        var failed = new List<string>();
        MainShellWindow.AskArcademyRetry = _ => { asked++; return Task.FromResult(answer); };
        MainShellWindow.ShowArcademyOpenFailed = (_, body) => { failed.Add(body); return Task.CompletedTask; };
        PlayTabView.LaunchGame = launched.Add;
        GameWindow.ShowArcademyBootError = _ => { };
        GameWindow.ArcademyBootFailedThisSession = false;
        var w = new GameWindow(GameWindow.ArcademySpec);
        var w2 = new GameWindow(GameWindow.ArcademySpec);
        try
        {
            // No failure yet: straight through, no question.
            Assert.True(shell.LaunchPlayArcademyAsync().IsCompleted);
            Assert.Equal(new[] { "arcademy" }, launched);
            Assert.Equal(0, asked);

            // A page boot-error remembers the failure for the next click.
            w.Show();
            w.HandleMessage("{\"type\":\"boot-error\",\"msg\":\"renderer failed\"}");
            Assert.True(GameWindow.ArcademyBootFailedThisSession);
            Assert.Null(GameWindow.OpenForTests("arcademy"));

            // "No" spares a second black window; "Yes" opens it.
            answer = false;
            shell.LaunchPlayArcademyAsync().GetAwaiter().GetResult();
            Assert.Equal(1, asked);
            Assert.Single(launched);
            answer = true;
            shell.LaunchPlayArcademyAsync().GetAwaiter().GetResult();
            Assert.Equal(2, asked);
            Assert.Equal(2, launched.Count);

            // A boot that reaches ready clears the memory: no question next time.
            w2.Show();
            w2.HandleMessage("{\"type\":\"ready\"}");
            Assert.False(GameWindow.ArcademyBootFailedThisSession);
            w2.Close();
            shell.LaunchPlayArcademyAsync().GetAwaiter().GetResult();
            Assert.Equal(2, asked);
            Assert.Equal(3, launched.Count);

            // Opening throws: WPF's arcademy_open_failed_body with the reason.
            PlayTabView.LaunchGame = _ => throw new InvalidOperationException("no web runtime");
            shell.LaunchPlayArcademyAsync().GetAwaiter().GetResult();
            Assert.Equal(Loc.GetF("arcademy_open_failed_body", "no web runtime"), Assert.Single(failed));
            Assert.Contains("no web runtime", failed[0]);
        }
        finally
        {
            w.Close(); w2.Close();
            (MainShellWindow.AskArcademyRetry, MainShellWindow.ShowArcademyOpenFailed, PlayTabView.LaunchGame, GameWindow.ShowArcademyBootError) = (oldAsk, oldShow, oldLaunch, oldBootShow);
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
