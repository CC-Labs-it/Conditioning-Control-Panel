using System;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private static readonly GameWindow.Game GoonDuckSpec = new("goon", "launcher_game_goon_title", "goon/index.html");

    private static void RunGoonDuck(Action<MainShellWindow> body) => Run((shell, _) =>
    {
        var oldLogin = CoreAccount.IsLoggedInProvider;
        var added = !GameWindow.Games.ContainsKey("goon");
        if (added) GameWindow.Games.Add("goon", GoonDuckSpec);
        CoreAccount.IsLoggedInProvider = () => true;
        try
        {
            shell.Show();
            shell.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            body(shell);
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            if (added) GameWindow.Games.Remove("goon");
            CoreAccount.IsLoggedInProvider = oldLogin;
        }
    });

    [Theory]
    [InlineData(WindowState.Normal, WindowState.Normal)]
    [InlineData(WindowState.Maximized, WindowState.Maximized)]
    [InlineData(WindowState.FullScreen, WindowState.Normal)]
    public void GoonDuck_PlayLaunchMinimizesAndCloseRestoresPanel(WindowState initial, WindowState expected) => RunGoonDuck(shell =>
    {
        GameWindow? focused = null;
        var oldFocus = GameWindow.GoonFocusPageForTests;
        GameWindow.GoonFocusPageForTests = w => focused = w;
        try
        {
            shell.WindowState = initial;
            shell.LaunchPlayGoon();
            var w = GameWindow.OpenForTests("goon");
            Assert.NotNull(w);
            Assert.Same(w, focused);
            Assert.Equal(WindowState.Minimized, shell.WindowState);
            var activated = false;
            w!.GoonActivatePanelForTests = () => { activated = true; shell.Activate(); };
            w.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(activated);
            Assert.Equal(expected, shell.WindowState);
            Assert.True(shell.IsActive);
        }
        finally { GameWindow.GoonFocusPageForTests = oldFocus; }
    });

    [Fact]
    public void GoonDuck_SkipsMinimizedHiddenOrDisabledAndPreservesUserState() => RunGoonDuck(shell =>
    {
        shell.WindowState = WindowState.Minimized;
        shell.LaunchPlayGoon();
        var w1 = GameWindow.OpenForTests("goon")!;
        Assert.Equal(WindowState.Minimized, shell.WindowState);
        w1.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(WindowState.Minimized, shell.WindowState);

        shell.WindowState = WindowState.Normal;
        shell.Hide();
        Dispatcher.UIThread.RunJobs();
        shell.LaunchPlayGoon();
        var w2 = GameWindow.OpenForTests("goon")!;
        Assert.False(shell.IsVisible);
        Assert.Equal(WindowState.Normal, shell.WindowState);
        w2.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.IsVisible);

        shell.Show();
        shell.WindowState = WindowState.Normal;
        Dispatcher.UIThread.RunJobs();
        var wNoDuck = GameWindow.Launch("goon", shell, duckMainWindow: false)!;
        Assert.Equal(WindowState.Normal, shell.WindowState);
        wNoDuck.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(WindowState.Normal, shell.WindowState);

        shell.WindowState = WindowState.Maximized;
        shell.LaunchPlayGoon();
        var w3 = GameWindow.OpenForTests("goon")!;
        Assert.Equal(WindowState.Minimized, shell.WindowState);
        shell.WindowState = WindowState.Normal;
        Assert.Same(w3, GameWindow.Launch("goon", shell));
        Assert.Equal(WindowState.Normal, shell.WindowState);
        w3.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(WindowState.Normal, shell.WindowState);

        shell.LaunchPlayGoon();
        var w4 = GameWindow.OpenForTests("goon")!;
        Assert.Equal(WindowState.Minimized, shell.WindowState);
        shell.Hide();
        Dispatcher.UIThread.RunJobs();
        w4.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.IsVisible);
        Assert.Equal(WindowState.Minimized, shell.WindowState);
    });

    [Fact]
    public void GoonDuck_PanicCloseAndRecoveryRestorePanel() => RunGoonDuck(shell =>
    {
        var oldNow = GameWindow.GoonUtcNow;
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        GameWindow.GoonUtcNow = () => now;
        try
        {
            shell.WindowState = WindowState.Maximized;
            shell.LaunchPlayGoon();
            Assert.NotNull(GameWindow.OpenForTests("goon"));
            Assert.Equal(WindowState.Minimized, shell.WindowState);
            GameWindow.CloseAllForPanic();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(GameWindow.OpenForTests("goon"));
            Assert.Equal(WindowState.Maximized, shell.WindowState);

            shell.WindowState = WindowState.Normal;
            shell.LaunchPlayGoon();
            var w = GameWindow.OpenForTests("goon")!;
            Assert.Equal(WindowState.Minimized, shell.WindowState);
            w.HandleMessage("{\"type\":\"ready\"}");
            for (var i = 0; i < 5; i++) { now = now.AddSeconds(5); w.CheckGoonWatch(now); }
            var next = Assert.Single(GameWindow.OpenWindowsForTests(), x => x.Spec.Id == "goon");
            Assert.NotSame(w, next);
            Assert.Equal(WindowState.Minimized, shell.WindowState);
            next.HandleMessage("{\"type\":\"ready\"}");
            for (var i = 0; i < 5; i++) { now = now.AddSeconds(5); next.CheckGoonWatch(now); }
            Assert.Null(GameWindow.OpenForTests("goon"));
            Assert.Equal(WindowState.Normal, shell.WindowState);
        }
        finally { GameWindow.GoonUtcNow = oldNow; }
    });
}
