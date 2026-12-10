using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Notifications;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c32 items 1 and 2. WPF sends every OS notice through its NotifyIcon, which is up only while the panel
/// is tucked into the tray or leashed (TrayIconService.cs:164-221), so with the panel on screen and no leash none
/// shows; and every TrayIconService.MinimizeToTray (:180) that is not the launcher's boot tuck carries the one-time
/// "minimized to tray" notice.</summary>
public sealed class TrayNoticeVisibilityTests
{
    private static Task Run(Func<MainShellWindow, List<(string Title, string Body)>, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var oldSink = OsNotifications.Sink;
        var oldAttention = MainShellWindow.RemoteJoinAttention;
        var oldQuery = MainShellWindow.TrayItemQuery;
        var accepted = CoreSettings.Current.HasAcceptedAgeVerification;
        CoreSettings.Current.HasAcceptedAgeVerification = true;
        var notices = new List<(string Title, string Body)>();
        OsNotifications.Sink = (t, b) => notices.Add((t, b));
        MainShellWindow.RemoteJoinAttention = _ => { };
        var shell = new MainShellWindow();
        try { await body(shell, notices); }
        finally
        {
            CoreEngine.Stop();
            OsNotifications.Sink = oldSink;
            MainShellWindow.RemoteJoinAttention = oldAttention;
            MainShellWindow.TrayItemQuery = oldQuery;
            MainShellWindow.TraySandboxed = () => global::ConditioningControlPanel.Services.SandboxNet.Active;
            CoreSettings.Current.HasAcceptedAgeVerification = accepted;
            shell.MarkExitRequestedForTest();
            shell.Close();
            shell.Tray?.Dispose();
            TrayIcon.SetIcons(Application.Current!, null!);
            LocalizationManager.Instance.SetLanguage(language);
        }
    });

    private static void Invoke(MainShellWindow shell, string method, params object[] args) =>
        typeof(MainShellWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(shell, args);

    private static (string, string) FirstMinimize => (Loc.Get("app_title"), Loc.Get("tray_balloon_body"));

    [Fact]
    public Task RemoteControllerJoinedShowsOnlyWhileThePanelIsAway() => Run((shell, notices) =>
    {
        Invoke(shell, "NotifyRemoteControllerJoined");   // never shown: as if tucked into the tray
        Assert.Equal(new[] { (Loc.Get("title_remote_controller_joined"), Loc.Get("msg_remote_controller_joined")) }, notices);
        shell.Show();
        Dispatcher.UIThread.RunJobs();
        Invoke(shell, "NotifyRemoteControllerJoined");   // WPF MainWindow.RemoteControl.cs:1558: the icon is down
        Assert.Single(notices);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ScheduledEndShowsOnlyWhileThePanelIsAway() => Run((shell, notices) =>
    {
        shell.Show();
        Dispatcher.UIThread.RunJobs();
        Invoke(shell, "ApplySchedulerAction", SchedulerRun.Action.Stop);   // WPF StartStop.cs:880
        Assert.Empty(notices);
        shell.Hide();
        Invoke(shell, "ApplySchedulerAction", SchedulerRun.Action.Stop);
        Assert.Equal(new[] { (Loc.Get("scheduler_ended_title"), Loc.Get("scheduler_ended_body")) }, notices);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ScheduledStartTucksAwayWithTheFirstMinimizeNoticeThenItsOwn() => Run((shell, notices) =>
    {
        var s = CoreSettings.Current;
        s.FlashEnabled = s.SubliminalEnabled = s.BubblesEnabled = s.BouncingTextEnabled = false;
        s.LockCardEnabled = s.PopQuizEnabled = s.MindWipeEnabled = s.MandatoryVideosEnabled = s.BubbleCountEnabled = false;
        PanicAftermath.EndQuiet();
        CoreEngine.Start();   // already running: the real start path without a portal bind or effects
        shell.Show();
        shell.CreateTray();
        shell.TrayHostPresent = () => true;
        Dispatcher.UIThread.RunJobs();
        Invoke(shell, "ApplySchedulerAction", SchedulerRun.Action.Start);   // WPF StartStop.cs:863-865
        Assert.False(shell.IsVisible);
        Assert.Equal(new[] { FirstMinimize, (Loc.Get("scheduler_started_title"), Loc.Get("scheduler_started_body")) }, notices);
        return Task.CompletedTask;
    });

    [Fact]
    public Task StartMinimizedCarriesTheFirstMinimizeNotice() => Run(async (shell, notices) =>
    {
        MainShellWindow.TraySandboxed = () => false;
        MainShellWindow.TrayItemQuery = () => TrayItemState.Held;
        shell.Show();
        shell.CreateTray();
        await shell.HideToTrayOnceHeld();   // WPF MainWindow.xaml.cs:3858 MinimizeToTray()
        Assert.False(shell.IsVisible);
        Assert.Equal(new[] { FirstMinimize }, notices);
        shell.ShowFromTray();
        shell.TrayHostPresent = () => true;
        shell.Close();                      // X to the tray: the notice is once a run
        Assert.False(shell.IsVisible);
        Assert.Single(notices);
    });

    [Fact]
    public Task AGameTuckCarriesTheFirstMinimizeNoticeOnce() => Run((shell, notices) =>
    {
        shell.Show();
        shell.CreateTray();
        shell.TrayHostPresent = () => true;
        Dispatcher.UIThread.RunJobs();
        shell.MinimizeToTrayForChaos();     // WPF MainWindow.RemoteControl.cs:1546 is MinimizeToTray()
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { FirstMinimize }, notices);
        shell.ShowFromTray();
        shell.MinimizeToTrayForChaos();
        Dispatcher.UIThread.RunJobs();
        Assert.Single(notices);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ABootTuckForTheLauncherStaysQuiet() => Run((shell, notices) =>
    {
        shell.Show();
        shell.CreateTray();
        shell.TrayHostPresent = () => true;
        shell.HideForLauncher(quiet: true);   // WPF MainWindow.Launcher.cs:32 balloon: !quiet
        Assert.Empty(notices);
        return Task.CompletedTask;
    });
}
