using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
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
    private static FriendNotice? Notice() => FriendNotices.Current?.Stack.Visible.SingleOrDefault(n => n.FriendId == "ccp:online-media");
    private static string[] Texts() => FriendNotices.Current!.GetLogicalDescendants().OfType<TextBlock>()
        .Select(t => t.Inlines is { Count: > 0 } runs ? string.Concat(runs.OfType<global::Avalonia.Controls.Documents.Run>().Select(r => r.Text)) : t.Text ?? "").ToArray();
    [Fact]
    public void SpentNoticeWaitsOutAHoldThenOffersPlansInTheCornerStack() => Run((shell, s) =>
    {
        FriendsLanding.World = () => Session;
        ScrolllerAllowance.Charge(ScrolllerAllowance.LimitBytes);   // SpentReached, on the real event path
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Notice());
        Assert.True(shell.OnlineSpentPolling);
        FriendsLanding.World = () => Quiet; shell.ReleaseOnlineSpentNotice(); // what the 3 s wait timer runs
        Dispatcher.UIThread.RunJobs();
        var n = Assert.IsType<FriendNotice>(Notice());
        Assert.Equal(Loc.Get("online_meter_label"), n.Name);
        Assert.False(shell.OnlineSpentPolling);
        Assert.Contains(Loc.Get("online_toast_spent"), Texts());
        Assert.Contains(Loc.Get("online_see_plans"), Texts());
        Assert.Contains(FriendNotices.Current!.GetLogicalDescendants().OfType<OnlineMeterRing>(), r => r.Percent == 100 && r.Tone == OnlineMeterTone.Spent);
        shell.ReleaseOnlineSpentNotice();
        Assert.Single(FriendNotices.Current!.Stack.All);
    });
    [Fact]
    public void NoticeShowsWhilePanelIsMinimized() => Run((shell, _) =>
    {
        FriendsLanding.World = () => Quiet;
        shell.WindowState = WindowState.Minimized;
        ScrolllerAllowance.Charge(ScrolllerAllowance.LimitBytes);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(Notice());
        Assert.True(FriendNotices.Current!.IsVisible);
    });
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyAHoldPutsAFoldedNoticeBack(bool hold) => Run((shell, _) =>
    {
        FriendsLanding.World = () => Quiet;
        ScrolllerAllowance.Charge(ScrolllerAllowance.LimitBytes);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(Notice());
        if (hold) FriendsLanding.World = () => Session;
        FriendNotices.CloseAll(fold: true);   // what FriendsLanding.Tick does on a hold; expiry files Missed too
        Assert.Equal(hold, shell.OnlineSpentPolling);
        FriendsLanding.World = () => Quiet; shell.ReleaseOnlineSpentNotice();
        Assert.Equal(hold, Notice() != null);
    });
    private static void Platform()
    {
        if (Application.Current is null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
    private static void Run(Action<MainShellWindow, AppSettings> body) => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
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
            FriendNotices.CloseAll();
            Dispatcher.UIThread.RunJobs();
            ScrolllerAllowance.ResetForTests();
            (ScrolllerAllowance.PlanProvider, ScrolllerAllowance.Now, ScrolllerAllowance.AccountProvider,
                ScrolllerAllowance.LedgerPath, ScrolllerAllowance.LegacyLedgerPath, FriendsLanding.World) = saved;
            svc.SealForReset();
            ConditioningControlPanel.CoreSettings.ServiceProvider = oldSettings;
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });
}
