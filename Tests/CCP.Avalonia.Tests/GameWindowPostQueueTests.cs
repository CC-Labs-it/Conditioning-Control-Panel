using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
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

/// <summary>WPF ChaosWebViewHost.cs:201, 801-812, 1724-1728, 1754-1762, 1784:
/// host-to-page posts before ready are queued and flushed FIFO on ready, and cleared on close and panic.</summary>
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
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            CoreAccount.IsLoggedInProvider = () => false;
            var root = Directory.CreateTempSubdirectory("game-post-queue-").FullName;
            var server = new WebAssetServer(root);
            GameWindow.Server = () => server;
            try
            {
                var window = GameWindow.Launch("breakoutdemo");
                Assert.NotNull(window);
                Dispatcher.UIThread.RunJobs();
                var delivered = new List<JObject>();
                window!.Web.ScriptInvoker = script =>
                {
                    if (ParseDeliveredFrame(script) is { } frame) delivered.Add(frame);
                    return Task.FromResult<string?>(null);
                };
                body(window, delivered);
            }
            finally
            {
                GameWindow.CloseAllForPanic();
                Dispatcher.UIThread.RunJobs();
                GameWindow.Server = oldServer;
                CoreAccount.IsLoggedInProvider = oldAccount;
                CoreSettings.ServiceProvider = oldSettings;
                server.Dispose();
                Directory.Delete(root, true);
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
}
