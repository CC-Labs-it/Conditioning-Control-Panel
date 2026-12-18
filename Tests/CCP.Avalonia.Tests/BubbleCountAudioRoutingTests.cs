using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Platform;
using LibVLCSharp.Shared;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class BubbleCountAudioRoutingTests
{
    private static readonly BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Set(BubbleCountWindow game, string field, object value) => typeof(BubbleCountWindow).GetField(field, Instance)!.SetValue(game, value);
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Fact]
    public void BrowserPlayerContainsSinkRoutingAndReports()
    {
        var script = BrowserVideoSurface.BuildScript("http://localhost/clip", 0.5, "session", true);
        Assert.Contains("setSinkId", script);
        Assert.Contains("enumerateDevices", script);
        Assert.Contains("type:'sink'", script);
        var primary = BrowserVideoSurface.BuildScript("url", 0.5, "id", true, sinkLabel: "Speakers");
        var mirror = BrowserVideoSurface.BuildScript("url", 0, "id", false, sinkLabel: "Speakers");
        Assert.Contains("\"sinkLabel\":\"Speakers\"", primary);
        Assert.Contains("\"sinkLabel\":null", mirror);
    }

    [Fact]
    public Task BrowserVideoInstallsPermissionsBeforeNavigation() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        using var surface = new BrowserVideoSurface();
        var pending = new TaskCompletionSource<bool>();
        var installs = new List<string>();
        surface.View.SinkScriptInstaller = script =>
        {
            installs.Add(script);
            return pending.Task;
        };

        surface.View.NewScrolllerEngine()(true);
        Assert.Empty(Assert.Single(installs));
        Assert.Null(surface.View.ScrolllerGate);
        pending.SetResult(true);
        await Task.Yield();
        Assert.True(surface.View.ScrolllerGate);
    });

    [Fact]
    public Task BrowserVideoAllowsOnlyAssetOriginMicrophoneRequests() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        using var surface = new BrowserVideoSurface();
        var server = WebAssetServer.Shared;
        var ownPage = server.AssetUrl("clip.mp4");
        surface.Start(ownPage, true, 50);

        // The player page itself must hold the grant (WPF BrowserVideoSurface.cs:223-228), or the label probe never runs.
        Assert.True(surface.View.DecideSinkPermission(true, surface.View.Source!.AbsoluteUri));
        Assert.True(surface.View.AllowNavigation!(surface.View.Source!));
        Assert.False(surface.View.DecideSinkPermission(true, "about:blank"));
        Assert.False(surface.View.DecideSinkPermission(true, "https://example.test/"));
        Assert.False(surface.View.DecideSinkPermission(true, server.RelayOrigin));
        Assert.True(surface.View.DecideSinkPermission(true, ownPage));
        Assert.False(surface.View.DecideSinkPermission(false, ownPage));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("none")]
    [InlineData("close")]
    [InlineData("end")]
    public Task PlayingRoutesOnceAndIgnoresStaleGame(string terminal) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var game = new BubbleCountWindow { Content = new Grid() };
        var player = (MediaPlayer)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MediaPlayer));
        GC.SuppressFinalize(player);
        var playerField = typeof(BubbleCountWindow).GetField("_player", BindingFlags.Static | BindingFlags.NonPublic)!;
        var oldVolume = CoreSettings.Current.MasterVolume;
        var oldDevice = CoreSettings.Current.AudioOutputDeviceId;
        var calls = 0;
        try
        {
            Set(game, "_gameCompleted", false); playerField.SetValue(null, player);
            CoreSettings.Current.MasterVolume = 37; CoreSettings.Current.AudioOutputDeviceId = "saved-device";
            game.RouteAudio = (actual, volume) => { Assert.Same(player, actual); Assert.Equal(72, volume); /* master 37 on LibVLC's cubic scale (preview bug 3) */ Assert.Equal("saved-device", CoreSettings.Current.AudioOutputDeviceId); calls++; };
            var playing = game.NativePlayingHandler(player);
            playing(); playing();
            if (terminal == "close") Set(game, "_closed", true);
            if (terminal == "end") Set(game, "_videoEnded", true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(terminal == "none" ? 1 : 0, calls);
        }
        finally { playerField.SetValue(null, null); CoreSettings.Current.MasterVolume = oldVolume; CoreSettings.Current.AudioOutputDeviceId = oldDevice; game.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task BrowserClickRestacksLiveBubblesUnlessClosed(bool close) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var game = new BubbleCountWindow { Content = new Grid() };
        var saved = CountBubble.Restack;
        var calls = new List<Window>();
        try
        {
            game.Show(); Dispatcher.UIThread.RunJobs();
            Set(game, "_gameCompleted", false);
            CountBubble.Restack = (bubble, owner) => { Assert.Same(game, owner); calls.Add(bubble); };
            var bubbles = (List<CountBubble>)typeof(BubbleCountWindow).GetField("_activeBubbles", Instance)!.GetValue(game)!;
            bubbles.Add(new CountBubble(null, 120, 0, 0, new Random(1), null, game, _ => true));
            bubbles.Add(new CountBubble(null, 120, 0, 0, new Random(2), null, game, _ => true));
            calls.Clear();
            using var message = JsonDocument.Parse("{\"type\":\"click\"}");
            typeof(BubbleCountWindow).GetMethod("OnBrowserMessage", Instance)!.Invoke(game, new object[] { message.RootElement });
            if (close) game.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(close ? 0 : 2, calls.Count);
            if (!close) Assert.NotSame(calls[0], calls[1]);
        }
        finally { game.Close(); CountBubble.Restack = saved; BubbleCountWindow.ForceCloseAll(); }
        return Task.CompletedTask;
    });
}
