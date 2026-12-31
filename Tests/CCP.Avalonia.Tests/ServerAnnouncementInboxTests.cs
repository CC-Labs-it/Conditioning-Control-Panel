using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>shell-inbox: the server announcement poster (WPF MainWindow.Marquee.cs:881) goes through the startup
/// ladder - a "📣" row while quiet, the popup otherwise - and every dismissal records both halves.</summary>
public sealed class ServerAnnouncementInboxTests
{
    private sealed class FakeProxy : HttpMessageHandler
    {
        public readonly List<string> Calls = new();
        public string[] AnnouncementCalls
        {
            get { lock (Calls) return Calls.Where(c => c.StartsWith("GET /config/announcement", StringComparison.Ordinal)).ToArray(); }
        }
        public TaskCompletionSource<bool>? AnnouncementRelease;
        public string AnnouncementId = "a1";
        public string? Promo;   // the raw "promo" object, appended to the reply when set
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            lock (Calls) Calls.Add(r.Method + " " + path + r.RequestUri.Query + " " + r.Content?.ReadAsStringAsync().Result);
            if (path == "/config/announcement" && AnnouncementRelease != null) await AnnouncementRelease.Task;
            var body = path == "/config/announcement"
                ? "{\"enabled\":true,\"id\":\"a1\",\"title\":\"The Spiral is open\",\"message\":\"Come\\n\\n  in,   dear.\"}"
                : "{}";
            body = body.Replace("\"id\":\"a1\"", "\"id\":\"" + AnnouncementId + "\"");
            if (path == "/config/announcement" && Promo != null) body = body[..^1] + ",\"promo\":" + Promo + "}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    private static Task Run(Func<FakeProxy, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (!System.OperatingSystem.IsWindows()) AmbientBeatLoopsTests.Setup();
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;   // the profile TestUserDataProfile seeded (feature intros spent)
        var (oldId, oldDismissed) = (s.UnifiedId, s.DismissedAnnouncementId);
        s.UnifiedId = "u1";
        s.DismissedAnnouncementId = null;
        var fake = new FakeProxy();
        StartupLadder.ResetForTests();
        MainShellWindow.AnnouncementClient = () => new V2AuthService(() => s, fake);
        try { await body(fake); }
        finally
        {
            MainShellWindow.AnnouncementClient = null;
            StartupLadder.ResetForTests();
            (s.UnifiedId, s.DismissedAnnouncementId) = (oldId, oldDismissed);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task PanicClosesWithoutDismissalAndParksAnInFlightAnnouncement() => Run(async fake =>
    {
        var shell = new MainShellWindow();
        var popup = new AnnouncementPopup("old", "Old", "Body", null);
        var release = fake.AnnouncementRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            shell.Show();
            popup.Show();
            var fetch = shell.CheckServerAnnouncementAsync();
            await Until(() => fake.AnnouncementCalls.Length > 0);
            Assert.False(fetch.IsCompleted);
            PanicSurfaces.All.Single(row => row.Id == "announcement").Stop(shell);
            Assert.False(popup.IsVisible);
            release.TrySetResult(true);
            await fetch;
            Assert.Equal("announcement:a1", Assert.Single(StartupLadder.Inbox.Items).Key);
            Assert.True(string.IsNullOrEmpty(CoreSettings.Current.DismissedAnnouncementId));
            Assert.DoesNotContain(fake.Calls, c => c.StartsWith("POST"));
        }
        finally
        {
            release.TrySetResult(true);
            if (popup.IsVisible) popup.Close();
            shell.Close();
        }
    });

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Yield(); }
    }

    [Fact]
    public Task QuietLaunchParksTheAnnouncementAndDismissRecordsBothHalves() => Run(async fake =>
    {
        StartupLadder.BeginFirstLaunchQuiet(TimeSpan.FromMinutes(10));
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            await shell.CheckServerAnnouncementAsync();
            Dispatcher.UIThread.RunJobs();

            Assert.Contains("GET /config/announcement?unified_id=u1 ", fake.Calls);
            var row = Assert.Single(StartupLadder.Inbox.Items);
            Assert.Equal("announcement:a1", row.Key);
            Assert.Equal("📣", row.Glyph);
            Assert.Equal("The Spiral is open", row.Title);
            Assert.Equal("Come in, dear.", row.Summary);

            var badge = shell.Named<Button>("BtnInbox")!;
            Click(badge);
            Dispatcher.UIThread.RunJobs();
            var flyout = TopLevel.GetTopLevel(shell)!.GetVisualDescendants().OfType<InboxFlyout>().Single();
            flyout.UpdateLayout();
            Click(flyout.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("dismiss")));
            await Until(() => fake.Calls.Any(c => c.StartsWith("POST")));

            Assert.Equal("a1", CoreSettings.Current.DismissedAnnouncementId);
            Assert.Contains("POST /v2/announcement/dismiss {\"unified_id\":\"u1\",\"announcement_id\":\"a1\"}", fake.Calls);
            Assert.Empty(StartupLadder.Inbox.Items);

            // dismissed: the next check fetches and stays silent
            await shell.CheckServerAnnouncementAsync();
            Assert.Empty(StartupLadder.Inbox.Items);
        }
        finally { shell.Close(); }
    });

    [Fact]
    public Task OpeningTheRowShowsTheAnnouncementPopup() => Run(async fake =>
    {
        StartupLadder.BeginFirstLaunchQuiet(TimeSpan.FromMinutes(10));
        var opened = new List<AnnouncementPopup>();
        using var sub = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => { if (w is AnnouncementPopup p) opened.Add(p); });
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromSeconds(7)); // queue the startup callback
            await shell.CheckServerAnnouncementAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Single(fake.Calls.Where(c => c.StartsWith("GET /config/announcement", StringComparison.Ordinal)));
            Assert.Empty(opened);

            Click(shell.Named<Button>("BtnInbox")!);
            Dispatcher.UIThread.RunJobs();
            var flyout = TopLevel.GetTopLevel(shell)!.GetVisualDescendants().OfType<InboxFlyout>().Single();
            flyout.UpdateLayout();
            Click(flyout.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("open")));
            Dispatcher.UIThread.RunJobs();

            // The explicit check consumed the startup timer. Crossing its old deadline must
            // not re-file the announcement just opened from the inbox.
            ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromSeconds(7));
            Dispatcher.UIThread.RunJobs();
            var popup = Assert.Single(opened);
            Assert.Equal("The Spiral is open", popup.FindControl<TextBlock>("TxtTitle")!.Text);
            // The delayed startup check may finish after the user has opened the row.
            await shell.CheckServerAnnouncementAsync();
            Assert.Single(opened);
            Assert.Empty(StartupLadder.Inbox.Items);
            ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromSeconds(7));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(StartupLadder.Inbox.Items); // the startup timer must not re-file the row just opened
        }
        finally { shell.Close(); foreach (var p in opened) p.Close(); }
    });

    [Fact]
    public Task ClosedShellCancelsItsStartupAnnouncementCheck() => Run(fake =>
    {
        var shell = new MainShellWindow();
        shell.Show();
        shell.Close();
        ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromSeconds(7));
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(fake.Calls, c => c.Contains("/config/announcement", StringComparison.Ordinal));
        Assert.Empty(StartupLadder.Inbox.Items);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ScheduledCheckRunsOnceOnTheStartupClock() => Run(async fake =>
    {
        StartupLadder.BeginFirstLaunchQuiet(TimeSpan.FromMinutes(10));
        var clock = Assert.IsType<StartupLadder.TestClock>(StartupLadder.Time);
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            clock.Advance(TimeSpan.FromSeconds(6));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(fake.AnnouncementCalls);
            clock.Advance(TimeSpan.FromSeconds(1));
            await Until(() => StartupLadder.Inbox.Items.Count == 1);
            Assert.Single(fake.AnnouncementCalls);
            Assert.Equal("announcement:a1", Assert.Single(StartupLadder.Inbox.Items).Key);
            clock.Advance(TimeSpan.FromSeconds(20));
            Dispatcher.UIThread.RunJobs();
            Assert.Single(fake.AnnouncementCalls);
        }
        finally { shell.Close(); }
    });

    [Fact]
    public Task ClosingShellCancelsItsScheduledCheck() => Run(async fake =>
    {
        var clock = Assert.IsType<StartupLadder.TestClock>(StartupLadder.Time);
        var shell = new MainShellWindow();
        shell.Show();
        Assert.Single(clock.Timers);
        shell.Close();
        Assert.Empty(clock.Timers);
        clock.Advance(TimeSpan.FromSeconds(7));
        Dispatcher.UIThread.RunJobs();
        await shell.CheckServerAnnouncementAsync();
        Assert.Empty(fake.AnnouncementCalls);
        Assert.Empty(StartupLadder.Inbox.Items);
    });

    [Fact]
    public Task ResponseArrivingAfterShellClosesCannotPublish() => Run(async fake =>
    {
        StartupLadder.BeginFirstLaunchQuiet(TimeSpan.FromMinutes(10));
        fake.AnnouncementRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var shell = new MainShellWindow();
        Task? check = null;
        try
        {
            shell.Show();
            check = shell.CheckServerAnnouncementAsync();
            await Until(() => fake.AnnouncementCalls.Length == 1);
            Assert.Single(fake.AnnouncementCalls);
            shell.Close();
            fake.AnnouncementRelease.SetResult(true);
            await check;
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(StartupLadder.Inbox.Items);
        }
        finally
        {
            fake.AnnouncementRelease.TrySetResult(true);
            if (check != null) await check;
            shell.Close();
        }
    });

    [Fact]
    public Task DifferentAnnouncementIdStillRoutes() => Run(async fake =>
    {
        StartupLadder.BeginFirstLaunchQuiet(TimeSpan.FromMinutes(10));
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            await shell.CheckServerAnnouncementAsync();
            Assert.Equal("announcement:a1", Assert.Single(StartupLadder.Inbox.Items).Key);
            StartupLadder.Inbox.Items.Clear();
            fake.AnnouncementId = "a2";
            await shell.CheckServerAnnouncementAsync();
            Assert.Equal("announcement:a2", Assert.Single(StartupLadder.Inbox.Items).Key);
        }
        finally { shell.Close(); }
    });

    [Fact]
    public Task AClosedShellCannotPostIntoTheNextShellsInbox() => Run(async fake =>
    {
        StartupLadder.BeginFirstLaunchQuiet(TimeSpan.FromMinutes(10));
        var shell = new MainShellWindow();
        shell.Show();
        shell.Close();
        await shell.CheckServerAnnouncementAsync();
        Assert.Empty(fake.Calls);
        Assert.Empty(StartupLadder.Inbox.Items);
    });

    [Fact]
    public Task NothingQuietOpensThePopupWhoseDismissRecordsTheAccount() => Run(async fake =>
    {
        var opened = new List<AnnouncementPopup>();
        using var sub = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => { if (w is AnnouncementPopup p) opened.Add(p); });
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            await shell.CheckServerAnnouncementAsync();
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(StartupLadder.Inbox.Items);
            var popup = Assert.Single(opened);
            Click(popup.FindControl<Button>("BtnDismiss")!);
            await Until(() => fake.Calls.Any(c => c.StartsWith("POST")));

            Assert.Equal("a1", CoreSettings.Current.DismissedAnnouncementId);
            Assert.Contains("POST /v2/announcement/dismiss {\"unified_id\":\"u1\",\"announcement_id\":\"a1\"}", fake.Calls);
            popup.Close();
        }
        finally { shell.Close(); foreach (var p in opened) p.Close(); }
    });
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnnouncementLinkRecordsAccountDismissalOnlyWhenOpened(bool opened) => Run(fake =>
    {
        const string url = "https://127.0.0.1/mod";
        const string dismissal = "POST /v2/announcement/dismiss {\"unified_id\":\"u1\",\"announcement_id\":\"a1\"}";
        var localDismissal = CoreSettings.Current.DismissedAnnouncementId;
        var launches = new List<string>();
        var (oldShell, oldIsWindows) = (ExternalOpener.Shell, ExternalOpener.IsWindows);
        var popup = new AnnouncementPopup("a1", "Announcement", "A mod is available", imageUrl: null, linkUrl: url);
        try
        {
            ExternalOpener.Shell = target => { launches.Add(target); return opened; };
            ExternalOpener.IsWindows = () => false;
            popup.Show();
            Click(popup.FindControl<Button>("BtnDownload")!);

            Assert.Equal(url, Assert.Single(launches));
            Assert.Equal(opened, fake.Calls.Contains(dismissal));
            Assert.Equal(localDismissal, CoreSettings.Current.DismissedAnnouncementId);
            Assert.True(popup.IsVisible);
        }
        finally
        {
            (ExternalOpener.Shell, ExternalOpener.IsWindows) = (oldShell, oldIsWindows);
            popup.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task StartupCheckWaitsSevenSecondsAndClosingReleasesIt() => Run(async fake =>
    {
        StartupLadder.BeginFirstLaunchQuiet(TimeSpan.FromMinutes(10));
        var clock = (StartupLadder.TestClock)StartupLadder.Time;
        var closed = new MainShellWindow();
        closed.Show(); closed.Close();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            clock.Advance(TimeSpan.FromSeconds(6));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(fake.Calls.Where(c => c.StartsWith("GET /config/announcement", StringComparison.Ordinal)));
            clock.Advance(TimeSpan.FromSeconds(1));
            await Until(() => StartupLadder.Inbox.UnreadCount > 0);
            Assert.Single(fake.Calls.Where(c => c.StartsWith("GET /config/announcement", StringComparison.Ordinal)));
            Assert.Single(StartupLadder.Inbox.Items);
            shell.Close();
            await shell.CheckServerAnnouncementAsync();
            Assert.Single(fake.Calls.Where(c => c.StartsWith("GET /config/announcement", StringComparison.Ordinal)));
        }
        finally { shell.Close(); }
    });

    [Fact]
    public Task ClosingDuringAnnouncementFetchCannotFileTheResponse() => Run(async fake =>
    {
        StartupLadder.BeginFirstLaunchQuiet(TimeSpan.FromMinutes(10));
        fake.AnnouncementRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            var check = shell.CheckServerAnnouncementAsync();
            Assert.Single(fake.Calls);
            shell.Close();
            fake.AnnouncementRelease.SetResult(true);
            await check;
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(StartupLadder.Inbox.Items);
        }
        finally { fake.AnnouncementRelease.TrySetResult(true); shell.Close(); }
    });

    /// <summary>WPF MainWindow.Marquee.cs:944-967: a valid promo opens the promo card, nothing else, and an answered
    /// card stays answered (WPF AnnouncementDismissal.Record: local slot plus the account record).</summary>
    [Fact]
    public Task AValidPromoOpensThePromoCardAndItsDismissalSticks() => Run(async fake =>
    {
        fake.Promo = "{\"layout\":\"tc-paper\",\"hook\":\"Half off\",\"rows\":[{\"label\":\"Super\",\"sub\":\"50% off\"}]}";
        var opened = new List<AnnouncementPopup>();
        using var sub = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => { if (w is AnnouncementPopup p) opened.Add(p); });
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            await shell.CheckServerAnnouncementAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(opened);
            var card = Assert.Single(PromoCardWindow.OpenForTests);
            Assert.Equal("Half off", card.Title);

            Click(card.FindControl<Button>("BtnClose")!);
            await Until(() => fake.Calls.Any(c => c.StartsWith("POST")));
            for (var i = 0; i < 300 && PromoCardWindow.OpenForTests.Count > 0; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); } // the fade out
            Assert.Empty(PromoCardWindow.OpenForTests);
            Assert.Equal("a1", CoreSettings.Current.DismissedAnnouncementId);
            Assert.Contains("POST /v2/announcement/dismiss {\"unified_id\":\"u1\",\"announcement_id\":\"a1\"}", fake.Calls);

            // a new shell (the next launch) fetches the same promo and shows nothing
            shell.Close();
            shell = new MainShellWindow();
            shell.Show();
            await shell.CheckServerAnnouncementAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, fake.AnnouncementCalls.Length);
            Assert.Empty(PromoCardWindow.OpenForTests);
            Assert.Empty(opened);
            Assert.Empty(StartupLadder.Inbox.Items);
        }
        finally { shell.Close(); PromoCardWindow.CloseForPanic(); foreach (var p in opened) p.Close(); }
    });

    /// <summary>WPF MainWindow.Marquee.cs:944-946, 965-967: a promo that breaks a limit (here no rows) is dropped and
    /// the ordinary popup opens.</summary>
    [Fact]
    public Task AnInvalidPromoOpensTheOrdinaryPopup() => Run(async fake =>
    {
        fake.Promo = "{\"layout\":\"tc-paper\",\"rows\":[]}";
        var opened = new List<AnnouncementPopup>();
        using var sub = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => { if (w is AnnouncementPopup p) opened.Add(p); });
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            await shell.CheckServerAnnouncementAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(PromoCardWindow.OpenForTests);
            Assert.Equal("The Spiral is open", Assert.Single(opened).FindControl<TextBlock>("TxtTitle")!.Text);
        }
        finally { shell.Close(); PromoCardWindow.CloseForPanic(); foreach (var p in opened) p.Close(); }
    });
}
