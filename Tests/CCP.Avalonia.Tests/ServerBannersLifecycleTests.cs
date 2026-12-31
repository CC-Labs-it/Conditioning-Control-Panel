using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Server banner startup timers and closed-shell guards (WPF MainWindow.Marquee.cs:702-719,
/// MainWindow.WindowChrome.cs:197): closing the shell disposes the 3 s marquee and 5 s update-banner
/// startup timers and prevents post-close callbacks or late responses from mutating settings or UI.
/// </summary>
public sealed class ServerBannersLifecycleTests
{
    private sealed class FakeFeed : HttpMessageHandler
    {
        public readonly List<string> Calls = new();
        public TaskCompletionSource<bool>? MarqueeRelease;
        public TaskCompletionSource<bool>? UpdateBannerRelease;
        public string MarqueeBody = "{\"message\":\"After close line\"}";
        public string UpdateBannerBody = "{\"enabled\":true,\"version\":\"99.0.0\",\"url\":\"https://cclabs.app/dl\"}";

        public int CountFor(string path)
        {
            lock (Calls) return Calls.Count(c => c == path);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            lock (Calls) Calls.Add(path);
            if (path == "/config/marquee" && MarqueeRelease != null) await MarqueeRelease.Task;
            if (path == "/config/update-banner" && UpdateBannerRelease != null) await UpdateBannerRelease.Task;
            var body = path == "/config/marquee" ? MarqueeBody
                : path == "/config/update-banner" ? UpdateBannerBody
                : "{}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    private sealed class PendingTimer(Action fire, TimeSpan delay) : IDisposable
    {
        public TimeSpan Delay { get; } = delay;
        public bool Disposed { get; private set; }
        public void Fire() => fire();
        public void Dispose() => Disposed = true;
    }

    private static Task Run(Func<FakeFeed, MainShellWindow, List<PendingTimer>, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var s = CoreSettings.Current;
            var savedMarquee = s.MarqueeMessage;
            var oldClient = MainShellWindow.AnnouncementClient;
            var fake = new FakeFeed();
            var timers = new List<PendingTimer>();
            MainShellWindow.AnnouncementClient = () => new V2AuthService(() => s, fake);
            var shell = new MainShellWindow();
            shell.ScheduleOnce = (fire, delay) =>
            {
                var t = new PendingTimer(fire, delay);
                timers.Add(t);
                return t;
            };
            try
            {
                await body(fake, shell, timers);
            }
            finally
            {
                fake.MarqueeRelease?.TrySetResult(true);
                fake.UpdateBannerRelease?.TrySetResult(true);
                shell.Close();
                MainShellWindow.AnnouncementClient = oldClient;
                s.MarqueeMessage = savedMarquee;
                Dispatcher.UIThread.RunJobs();
            }
        });

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
        }
    }

    [Fact]
    public Task ClosingShellDisposesStartupBannerTimersAndSuppressesPostCloseFires() => Run((fake, shell, timers) =>
    {
        CoreSettings.Current.MarqueeMessage = "before close";
        var pill = shell.Named<Button>("BtnUpdateAvailable")!;
        var initialTag = pill.Tag;

        shell.Show();
        Dispatcher.UIThread.RunJobs();

        var marqueeTimer = Assert.Single(timers, t => t.Delay == TimeSpan.FromSeconds(3));
        var updateTimer = Assert.Single(timers, t => t.Delay == TimeSpan.FromSeconds(5));
        Assert.False(marqueeTimer.Disposed);
        Assert.False(updateTimer.Disposed);

        shell.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(marqueeTimer.Disposed);
        Assert.True(updateTimer.Disposed);

        // Even if a queued startup callback executes after Close, it must not fetch or mutate state.
        marqueeTimer.Fire();
        updateTimer.Fire();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, fake.CountFor("/config/marquee"));
        Assert.Equal(0, fake.CountFor("/config/update-banner"));
        Assert.Equal("before close", CoreSettings.Current.MarqueeMessage);
        Assert.Null(shell.ServerUpdateUrl);
        Assert.Equal(initialTag, pill.Tag);
        return Task.CompletedTask;
    });

    [Fact]
    public Task InFlightMarqueeAndUpdateResponsesAfterCloseAreIgnored() => Run(async (fake, shell, _) =>
    {
        CoreSettings.Current.MarqueeMessage = "before close";
        var pill = shell.Named<Button>("BtnUpdateAvailable")!;
        var initialTag = pill.Tag;
        fake.MarqueeRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.UpdateBannerRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);

        shell.Show();
        Dispatcher.UIThread.RunJobs();

        var marqueeTask = shell.RefreshMarqueeFromServerAsync();
        var updateTask = shell.CheckServerUpdateBannerAsync();
        await Until(() => fake.CountFor("/config/marquee") == 1 && fake.CountFor("/config/update-banner") == 1);

        shell.Close();
        Dispatcher.UIThread.RunJobs();

        fake.MarqueeRelease.SetResult(true);
        fake.UpdateBannerRelease.SetResult(true);
        await Task.WhenAll(marqueeTask, updateTask);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("before close", CoreSettings.Current.MarqueeMessage);
        Assert.Null(shell.ServerUpdateUrl);
        Assert.Equal(initialTag, pill.Tag);
    });

    [Fact]
    public Task DirectServerBannerCallsOnClosedShellAreNoOps() => Run(async (fake, shell, _) =>
    {
        CoreSettings.Current.MarqueeMessage = "before close";
        var pill = shell.Named<Button>("BtnUpdateAvailable")!;
        var initialTag = pill.Tag;

        shell.Show();
        shell.Close();
        Dispatcher.UIThread.RunJobs();

        await shell.RefreshMarqueeFromServerAsync();
        await shell.CheckServerUpdateBannerAsync();
        shell.ApplyServerUpdateBanner("99.0.0", "https://cclabs.app/dl");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, fake.CountFor("/config/marquee"));
        Assert.Equal(0, fake.CountFor("/config/update-banner"));
        Assert.Equal("before close", CoreSettings.Current.MarqueeMessage);
        Assert.Null(shell.ServerUpdateUrl);
        Assert.Equal(initialTag, pill.Tag);
    });

    [Fact]
    public Task StartupBannerTimersFireWhileShellIsOpen() => Run(async (fake, shell, timers) =>
    {
        CoreSettings.Current.MarqueeMessage = "before open";
        var pill = shell.Named<Button>("BtnUpdateAvailable")!;

        shell.Show();
        Dispatcher.UIThread.RunJobs();

        var marqueeTimer = Assert.Single(timers, t => t.Delay == TimeSpan.FromSeconds(3));
        var updateTimer = Assert.Single(timers, t => t.Delay == TimeSpan.FromSeconds(5));

        marqueeTimer.Fire();
        updateTimer.Fire();
        await Until(() => CoreSettings.Current.MarqueeMessage == "After close line" && shell.ServerUpdateUrl != null);

        Assert.Equal("After close line", CoreSettings.Current.MarqueeMessage);
        Assert.Equal("https://cclabs.app/dl", shell.ServerUpdateUrl);
        Assert.Equal("UrgentUpdate", pill.Tag);
    });
}
