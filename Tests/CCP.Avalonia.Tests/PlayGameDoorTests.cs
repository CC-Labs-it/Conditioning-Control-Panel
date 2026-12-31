using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class PlayGameDoorTests
{
    [Theory]
    [InlineData("goon", "BtnPlayGoon")]
    [InlineData("arcademy", "BtnPlayArcademy")]
    public void DoorAvailabilityMatchesRegistration(string id, string name) => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        // Both hosts register on this head (Goon: GameWindow.Goon.cs, #5489; WPF MainWindow.PlayTab.cs:65-69).
        Assert.True(GameWindow.Games.ContainsKey(id));
        var view = new PlayTabView();
        var button = view.FindControl<Button>(name)!;
        Assert.True(button.IsEnabled);
        Assert.Null(ToolTip.GetTip(button));
    });

    // WPF GoonHostService.cs:290 StartUrl, no host-side gate (the sign-in door runs first).
    [Fact]
    public void GoonDoorOpensTheGoonPage() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        Assert.Equal("goon/index.html", GameWindow.Games["goon"].Page);
        Assert.Null(GameWindow.Games["goon"].Gate);
    });

    [Theory]
    [InlineData("goon", "BtnPlayGoon")]
    [InlineData("arcademy", "BtnPlayArcademy")]
    public void SignedOutOpensLoginBeforeLaunch(string id, string name) => WithDoor(id, name, (shell, button, calls) =>
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Single(shell.OwnedWindows.OfType<LoginDialog>());
        Assert.Empty(calls);
    });

    [Fact]
    public void BackRoomLaunchesSignedOut() => WithDoor("backroom", "BtnPlayBackRoom", (shell, button, calls) =>
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("backroom", Assert.Single(calls));
    });

    [Fact]
    public void ArcademyGateRunsAfterSignIn() => WithDoor("arcademy", "BtnPlayArcademy", (shell, button, calls) =>
    {
        bool gateCalled = false;
        GameWindow.Games["arcademy"] = new("arcademy", "launcher_game_arcademy_title", "", () => { gateCalled = true; return false; });
        PlayTabView.LaunchGame = id => { calls.Add(id); GameWindow.Launch(id); };
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(gateCalled);
        Assert.Empty(calls);
        foreach (var window in shell.OwnedWindows.ToArray()) window.Close();
        CoreAccount.IsLoggedInProvider = () => true;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(gateCalled);
        Assert.Equal("arcademy", Assert.Single(calls));
    });

    [Fact]
    public void BackRoomFailureShowsDialog() => WithDoor("backroom", "BtnPlayBackRoom", (shell, button, calls) =>
    {
        PlayTabView.LaunchGame = _ => throw new InvalidOperationException("door failure");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var dialog = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
        Assert.Contains("door failure", dialog.FindControl<TextBlock>("TxtMessage")!.Text);
    });

    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static void WithDoor(string id, string name, Action<MainShellWindow, Button, System.Collections.Generic.List<string>> test)
        => AvaloniaTestDispatcher.Run(() =>
        {
            Setup();
            var oldLogin = CoreAccount.IsLoggedInProvider;
            var oldLaunch = PlayTabView.LaunchGame;
            CoreAccount.IsLoggedInProvider = () => false;
            GameWindow.Games.TryGetValue(id, out var oldSpec);
            GameWindow.Games[id] = new(id, "launcher_game_" + id + "_title", "");
            var calls = new System.Collections.Generic.List<string>();
            PlayTabView.LaunchGame = calls.Add;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                shell.ShowTab("playeyes");
                Dispatcher.UIThread.RunJobs();
                var button = shell.Named<Control>("PlayTab")!.FindControl<Button>(name)!;
                Assert.True(button.IsEnabled);
                Assert.Null(ToolTip.GetTip(button));
                test(shell, button, calls);
            }
            finally
            {
                foreach (var window in shell.OwnedWindows.ToArray()) window.Close();
                shell.Close();
                if (oldSpec == null) GameWindow.Games.Remove(id);
                else GameWindow.Games[id] = oldSpec;
                CoreAccount.IsLoggedInProvider = oldLogin;
                PlayTabView.LaunchGame = oldLaunch;
            }
        });
}
