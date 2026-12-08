using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF ChaosWebViewHost.cs:201, 249-250, 801-812, 1724-1728, 1754-1762, 1784:
/// host-to-page posts before ready are queued and flushed FIFO on ready, and cleared on close, panic,
/// and navigation reset without leaking across hosts or sessions.</summary>
public sealed class GameWindowPostQueueTests
{
    private static JObject? ParseDeliveredFrame(string script)
    {
        const string marker = "})(";
        int start = script.LastIndexOf(marker, StringComparison.Ordinal);
        if (start < 0 || !script.EndsWith(");", StringComparison.Ordinal)) return null;
        var json = script.Substring(start + marker.Length, script.Length - start - marker.Length - 2);
        return JObject.Parse(json);
    }

    private static List<JObject> CaptureDelivered(GameWindow window)
    {
        var delivered = new List<JObject>();
        window.Web.ScriptInvoker = script =>
        {
            if (ParseDeliveredFrame(script) is { } frame) delivered.Add(frame);
            return Task.FromResult<string?>(null);
        };
        return delivered;
    }

    private static void Run(Action<GameWindow, List<JObject>> body)
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var oldSettings = CoreSettings.ServiceProvider;
            var oldServer = GameWindow.Server;
            var oldAccount = CoreAccount.IsLoggedInProvider;
            string? root = null;
            WebAssetServer? server = null;
            try
            {
                var service = new SettingsService();
                CoreSettings.ServiceProvider = () => service;
                CoreAccount.IsLoggedInProvider = () => false;
                root = Directory.CreateTempSubdirectory("game-post-queue-").FullName;
                server = new WebAssetServer(root);
                GameWindow.Server = () => server;
                var window = GameWindow.Launch("breakoutdemo");
                Assert.NotNull(window);
                Dispatcher.UIThread.RunJobs();
                body(window!, CaptureDelivered(window!));
            }
            finally
            {
                GameWindow.CloseAllForPanic();
                Dispatcher.UIThread.RunJobs();
                GameWindow.Server = oldServer;
                CoreAccount.IsLoggedInProvider = oldAccount;
                CoreSettings.ServiceProvider = oldSettings;
                server?.Dispose();
                if (root != null && Directory.Exists(root)) Directory.Delete(root, true);
            }
        });
    }

    [Fact]
    public void PostsBeforeReady_AreHeldAndFlushedFifoOnceReady() => Run((window, delivered) =>
    {
        Assert.False(window.IsReady);

        window.Post(new { type = "queued", seq = 1 });
        window.Post(new { type = "queued", seq = 2 });
        window.Post(new { type = "queued", seq = 3 });
        Assert.Empty(delivered);

        window.HandleMessage("{\"type\":\"ready\"}");

        Assert.True(window.IsReady);
        Assert.Equal(new[] { "queued", "queued", "queued", "init" }, delivered.Select(m => (string?)m["type"]));
        Assert.Equal(new[] { 1, 2, 3 }, delivered.Take(3).Select(m => (int)m["seq"]!));

        window.Post(new { type = "after-ready", seq = 4 });
        Assert.Equal(5, delivered.Count);
        Assert.Equal("after-ready", (string?)delivered[4]["type"]);
        Assert.Equal(4, (int)delivered[4]["seq"]!);
    });

    [Fact]
    public void CloseBeforeReady_ClearsQueuedPosts_AndLateReadyDoesNotFlush() => Run((window, delivered) =>
    {
        Assert.False(window.IsReady);

        window.Post(new { type = "queued", seq = 1 });
        window.Post(new { type = "queued", seq = 2 });
        Assert.Empty(delivered);

        window.Close();
        Dispatcher.UIThread.RunJobs();

        window.HandleMessage("{\"type\":\"ready\"}");
        window.Post(new { type = "after-close", seq = 3 });

        Assert.False(window.IsReady);
        Assert.Empty(delivered);
    });

    [Fact]
    public void PanicBeforeReady_ClearsQueuedPosts_AndLateReadyDoesNotFlush() => Run((window, delivered) =>
    {
        Assert.False(window.IsReady);

        window.Post(new { type = "queued", seq = 1 });
        window.Post(new { type = "queued", seq = 2 });
        Assert.Empty(delivered);

        GameWindow.CloseAllForPanic();
        Dispatcher.UIThread.RunJobs();

        Assert.False(GameWindow.IsAnyOpen());
        window.HandleMessage("{\"type\":\"ready\"}");
        window.Post(new { type = "after-panic", seq = 3 });

        Assert.False(window.IsReady);
        Assert.Empty(delivered);
    });

    [Fact]
    public void NavigationReset_ClearsStaleQueueAndRequeuesReloadWithoutDroppingInitialStartupPosts() => Run((window, delivered) =>
    {
        window.Web.NewScrolllerEngine()(true);
        var page = window.PageUrl!;

        // Posts queued before the initial navigation starts survive the first accepted navigation and flush FIFO.
        window.Post(new { type = "startup", seq = 1 });
        var first = new WebViewNavigationStartingEventArgs { Request = page };
        window.Web.OnNavigationStarted(null, first);
        Assert.False(first.Cancel);
        window.Post(new { type = "startup", seq = 2 });
        Assert.Empty(delivered);

        // A blocked navigation must not drop queued posts.
        var blocked = new WebViewNavigationStartingEventArgs { Request = new Uri("https://example.invalid/") };
        window.Web.OnNavigationStarted(null, blocked);
        Assert.True(blocked.Cancel);

        window.Web.OnNavigationCompleted(page);
        window.HandleMessage("{\"type\":\"ready\"}");
        Assert.True(window.IsReady);
        Assert.Equal(new[] { "startup", "startup", "init" }, delivered.Select(m => (string?)m["type"]));
        Assert.Equal(new[] { 1, 2 }, delivered.Take(2).Select(m => (int)m["seq"]!));

        // Reloading a ready document resets ready and queues frames until the reloaded page says ready.
        delivered.Clear();
        var reload = new WebViewNavigationStartingEventArgs { Request = page };
        window.Web.OnNavigationStarted(null, reload);
        Assert.False(reload.Cancel);
        Assert.False(window.IsReady);

        window.Post(new { type = "stale-reload", seq = 3 });
        Assert.Empty(delivered);

        // A replacement navigation before ready clears stale frames queued for the superseded load.
        var replaced = new WebViewNavigationStartingEventArgs { Request = page };
        window.Web.OnNavigationStarted(null, replaced);
        Assert.False(replaced.Cancel);
        window.Post(new { type = "fresh", seq = 4 });
        window.Web.OnNavigationCompleted(page);
        window.HandleMessage("{\"type\":\"ready\"}");
        Assert.True(window.IsReady);
        Assert.Equal(new[] { "fresh", "init" }, delivered.Select(m => (string?)m["type"]));
        Assert.Equal(4, (int)delivered[0]["seq"]!);

        // Explicit Load() resets ready and clears any queued posts.
        delivered.Clear();
        window.Load(GameWindow.Server());
        Assert.False(window.IsReady);
        window.Post(new { type = "after-load", seq = 5 });
        Assert.Empty(delivered);
        window.HandleMessage("{\"type\":\"ready\"}");
        Assert.Equal(new[] { "after-load", "init" }, delivered.Select(m => (string?)m["type"]));
        Assert.Equal(5, (int)delivered[0]["seq"]!);
    });

    [Fact]
    public void PostNow_BypassesReadyQueue_AndHostsDoNotLeakQueuedPostsAcrossSessions() => Run((window, delivered) =>
    {
        window.PostNow(new { type = "immediate", seq = 1 });
        window.Post(new { type = "queued", seq = 2 });

        Assert.Equal(new[] { "immediate" }, delivered.Select(m => (string?)m["type"]));
        Assert.False(window.IsReady);

        // A separate host instance must not receive frames queued on the first host.
        var other = new GameWindow(GameWindow.Games["breakoutdemo"]);
        try
        {
            other.Load(GameWindow.Server());
            other.Show();
            Dispatcher.UIThread.RunJobs();
            var otherDelivered = CaptureDelivered(other);
            other.HandleMessage("{\"type\":\"ready\"}");

            Assert.True(other.IsReady);
            Assert.Equal(new[] { "init" }, otherDelivered.Select(m => (string?)m["type"]));
        }
        finally
        {
            other.Close();
            Dispatcher.UIThread.RunJobs();
        }

        // Ready on the first host flushes only the queued frame, never re-sending the PostNow frame.
        window.HandleMessage("{\"type\":\"ready\"}");
        Assert.Equal(new[] { "immediate", "queued", "init" }, delivered.Select(m => (string?)m["type"]));

        // Closing the first host with pending posts and relaunching starts with an empty queue.
        window.Load(GameWindow.Server());
        window.Post(new { type = "abandoned", seq = 3 });
        window.Close();
        Dispatcher.UIThread.RunJobs();

        var relaunched = GameWindow.Launch("breakoutdemo");
        Assert.NotNull(relaunched);
        Assert.NotSame(window, relaunched);
        Dispatcher.UIThread.RunJobs();
        var relaunchedDelivered = CaptureDelivered(relaunched!);
        relaunched!.HandleMessage("{\"type\":\"ready\"}");

        Assert.True(relaunched.IsReady);
        Assert.Equal(new[] { "init" }, relaunchedDelivered.Select(m => (string?)m["type"]));
    });
}
