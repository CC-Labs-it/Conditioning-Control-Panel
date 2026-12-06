using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;
namespace CCP.Avalonia.Tests;
public sealed class OnlineMeterTests
{
    private static readonly DateTime SixPm = new(2026, 10, 20, 18, 0, 0);
    private static readonly LandingWorld Quiet = new(false, false, false, true, false, false), Session = new(false, false, false, true, false, false, SessionRunning: true);
    [Fact]
    public void SpentNoticeWaitsOutAHoldThenOffersPlans() => Run((shell, s) =>
    {
        var host = shell.Named<Panel>("NotificationHost")!;
        bool Toast() => host.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Loc.Get("online_toast_spent"));
        FriendsLanding.World = () => Session;
        ScrolllerAllowance.Charge(ScrolllerAllowance.LimitBytes);   // SpentReached, on the real event path
        Dispatcher.UIThread.RunJobs();
        Assert.False(Toast());
        FriendsLanding.World = () => Quiet; shell.ReleaseOnlineSpentNotice(); // what the 3 s wait timer runs
        Dispatcher.UIThread.RunJobs();
        Assert.True(Toast());
        var count = host.Children.Count;
        shell.ReleaseOnlineSpentNotice();
        Assert.Equal(count, host.Children.Count);
        Assert.Contains(host.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Loc.Get("online_see_plans"));
    });
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DisplayedNoticeFoldsOnHoldOrPausesWhileHovered(bool hold) => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var service = new global::ConditioningControlPanel.Avalonia.Helpers.NotificationService();
        service.RemoveLater = (remove, _) => remove();
        var host = new StackPanel();
        var now = SixPm;
        var queue = new OnlineSpentNoticeQueue();
        bool holding = false;
        using var toast = new global::ConditioningControlPanel.Avalonia.Helpers.OnlineSpentToast(service, host,
            () => holding, () => queue.Arm(now), "spent", null, null);
        var beats = global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Running;
        Assert.Contains(beats, b => ReferenceEquals(b.Owner, toast.Border));
        toast.Tick(4_000);
        if (hold)
        {
            holding = true; toast.Tick(50);
            Assert.Empty(host.Children);
            Assert.False(queue.TryRelease(now, true));
            Assert.True(queue.TryRelease(now, false));
            Assert.False(queue.TryRelease(now, false));
        }
        else
        {
            void Hover(bool on) => toast.Border.RaiseEvent(new PointerEventArgs(
                on ? InputElement.PointerEnteredEvent : InputElement.PointerExitedEvent, toast.Border,
                null!, null!, default, 0, PointerPointProperties.None, KeyModifiers.None));
            Hover(true);
            toast.Tick(20_000);
            Assert.Single(host.Children);
            Hover(false);
            toast.Tick(5_999);
            Assert.Single(host.Children);
            toast.Tick(1);
            Assert.Empty(host.Children);
            Assert.False(queue.Pending);
        }
        Assert.DoesNotContain(beats, b => ReferenceEquals(b.Owner, toast.Border));
    });
    [Fact]
    public void MinimizedNoticeFoldsDuringHoldAndReturnsOnRestore() => Run((shell, _) =>
    {
        var host = shell.Named<Panel>("NotificationHost")!;
        FriendsLanding.World = () => Quiet;
        ScrolllerAllowance.Charge(ScrolllerAllowance.LimitBytes);
        Dispatcher.UIThread.RunJobs();
        var (original, beats) = (host.Children.Last(), global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Running);
        var beat = beats.Single(b => ReferenceEquals(b.Owner, original));
        Assert.True(shell.OnlineSpentPolling);
        shell.WindowState = WindowState.Minimized;
        Assert.False(beat.IsTicking);
        FriendsLanding.World = () => Session;
        shell.ReleaseOnlineSpentNotice(); // The existing three-second queue poll, even while the beat is parked.
        Assert.DoesNotContain(original, host.Children);
        FriendsLanding.World = () => Quiet;
        shell.ReleaseOnlineSpentNotice();
        var replacement = host.Children.Last();
        Assert.NotSame(original, replacement);
        Assert.True(shell.OnlineSpentPolling);
        ((SteppedTime)global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time).Advance(TimeSpan.FromSeconds(20));
        shell.WindowState = WindowState.Normal;
        Assert.Contains(beats, b => ReferenceEquals(b.Owner, replacement) && b.IsTicking);
        global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.StepAll();
        Assert.Contains(replacement, host.Children.Where(c => c.IsHitTestVisible));
    }, stepBeatTime: true);
    [Fact]
    public void HelperRestoresBeatClockBeforeReturning() => AvaloniaTestDispatcher.Run(() =>
    {
        var previous = global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time;
        Run((_, _) => Assert.IsType<SteppedTime>(global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time), stepBeatTime: true);
        Assert.Same(previous, global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time);
    });
    private static void Platform()
    {
        if (Application.Current is null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
    private static void Run(Action<MainShellWindow, AppSettings> body, bool stepBeatTime = false) => AvaloniaTestDispatcher.Run(() =>
    {
        var oldTime = global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time;
        Platform();
        LocalizationManager.Instance.SetLanguage("en");
        var oldSettings = ConditioningControlPanel.CoreSettings.ServiceProvider;
        var svc = new SettingsService();
        ConditioningControlPanel.CoreSettings.ServiceProvider = () => svc;
        var s = svc.Current;
        (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented) = ("online", true, false);
        var saved = (ScrolllerAllowance.PlanProvider, ScrolllerAllowance.Now, ScrolllerAllowance.AccountProvider,
            ScrolllerAllowance.LedgerPath, ScrolllerAllowance.LegacyLedgerPath, FriendsLanding.World);
        ScrolllerAllowance.ResetForTests(); (ScrolllerAllowance.PlanProvider, ScrolllerAllowance.Now) = (() => ScrolllerPlan.Free, () => SixPm);
        (ScrolllerAllowance.AccountProvider, ScrolllerAllowance.LedgerPath, ScrolllerAllowance.LegacyLedgerPath) = (() => null, () => null, () => null);
        MainShellWindow? shell = null;
        try
        {
            if (stepBeatTime) global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time = new SteppedTime();
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            body(shell, s);
        }
        finally
        {
            if (shell != null)
            {
                foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
                shell.Close();
            }
            Dispatcher.UIThread.RunJobs();
            ScrolllerAllowance.ResetForTests();
            (ScrolllerAllowance.PlanProvider, ScrolllerAllowance.Now, ScrolllerAllowance.AccountProvider,
                ScrolllerAllowance.LedgerPath, ScrolllerAllowance.LegacyLedgerPath, FriendsLanding.World) = saved;
            svc.SealForReset();
            ConditioningControlPanel.CoreSettings.ServiceProvider = oldSettings;
            global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time = oldTime;
        }
    });
}
