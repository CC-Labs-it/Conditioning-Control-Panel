using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.4.5 offers the wearer's More signal on the remote HUD pill only
/// (ConditioningControlPanel/Windows/RemoteHud/RemoteHudWindow.cs:184): the Remote Control tab
/// (Views/Tabs/RemoteControlTabView.xaml) and the controller overlay (MainWindow.xaml:2532-2706) carry none.</summary>
public sealed class RemoteMoreSignalTests
{
    private sealed class FakeRelay : HttpMessageHandler
    {
        public readonly ConcurrentQueue<JObject> Emotes = new();
        public volatile string Poll = "{\"controller_connected\":true}";
        public volatile bool FailEmotes;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v2/remote/emote")
            {
                Emotes.Enqueue(JObject.Parse(await request.Content!.ReadAsStringAsync(ct)));
                if (FailEmotes) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}") };
            }
            var body = path == "/v2/remote/start" ? "{\"code\":\"ABC123\"}" : path == "/v2/remote/poll" ? Poll : "{}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    private static async Task WaitUntil(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Assert.True(done(), "Timed out waiting for the asynchronous UI action");
    }

    /// <summary>Any control that would offer More: a WPF-less name, or a label reading the More key.</summary>
    private static bool OffersMore(Visual root)
    {
        var more = Loc.Get("remote_hud_more");
        return root.GetVisualDescendants().OfType<Control>().Any(c =>
            (c.Name?.StartsWith("BtnRemoteMore", StringComparison.Ordinal) ?? false)
            || (c.Name?.StartsWith("TxtRemoteMoreStatus", StringComparison.Ordinal) ?? false)
            || c is Button { Content: string s } && s == more
            || c is TextBlock { Text: { } t } && t == more);
    }

    [Fact]
    public Task More_lives_on_the_hud_only_and_its_signal_reaches_the_controller() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var oldRelay = RemoteControlTabView.Relay;
        var oldAttention = MainShellWindow.RemoteJoinAttention;
        var oldSink = global::ConditioningControlPanel.Avalonia.Platform.OsNotifications.Sink;
        var fake = new FakeRelay();
        using var relay = new RemoteRelay(() => "token", () => "uid", "1", (_, _) => null, _ => { }, fake) { AutoPoll = false };
        RemoteControlTabView.Relay = new Lazy<RemoteRelay>(() => relay);
        MainShellWindow.RemoteJoinAttention = _ => { };
        global::ConditioningControlPanel.Avalonia.Platform.OsNotifications.Sink = (_, _) => { };
        Window? host = null;
        MainShellWindow? shell = null;
        try
        {
            var view = new RemoteControlTabView();
            host = new Window { Content = view, Width = 1200, Height = 900 };
            shell = new MainShellWindow();
            host.Show();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            await relay.StartAsync("light");
            await relay.PollOnceAsync();
            Dispatcher.UIThread.RunJobs();

            // The tab and the controller overlay: no More while a controller holds the remote.
            var overlay = shell.Named<Border>("RemoteControlOverlay")!;
            Assert.True(overlay.IsVisible);
            Assert.False(OffersMore(view));
            Assert.False(OffersMore(overlay));
            Assert.Null(shell.Named<Control>("BtnRemoteMoreOverlay"));
            Assert.Null(view.FindControl<Control>("BtnRemoteMore"));

            // The HUD pill keeps More, Easy, Stop in WPF's order.
            var hud = shell.RemoteHudPill!;
            Assert.True(hud.IsVisible);
            var names = hud.GetVisualDescendants().OfType<Button>().Select(b => b.Name).Where(n => n?.StartsWith("BtnHud_") == true).ToArray();
            Assert.Equal(new[] { "BtnHud_more", "BtnHud_easy", "BtnHud_stop" }, names);

            // More is a signal, never swallowed by the emote debounce, and confirms on the pill.
            Assert.True((await relay.SendEmoteAsync("hello", "", "custom")).ok);
            var more = hud.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BtnHud_more");
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var sent = Loc.GetF("remote_hud_sent", Loc.Get("remote_hud_more"));
            await WaitUntil(() => fake.Emotes.Count == 2 && hud.Subline == sent);
            var signal = fake.Emotes.Last();
            Assert.Equal("more", (string?)signal["text"]);
            Assert.Equal("signal", (string?)signal["kind"]);
            Assert.Equal("uid", (string?)signal["unified_id"]);

            fake.FailEmotes = true;
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntil(() => fake.Emotes.Count == 3 && hud.Subline == Loc.Get("remote_hud_not_sent"));

            // The controller leaves: the pill goes, as WPF's Refresh hides it.
            fake.Poll = "{\"controller_connected\":false}";
            await relay.PollOnceAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.False(hud.IsVisible);
        }
        finally
        {
            if (relay.IsActive) await relay.StopAsync();
            host?.Close();
            shell?.Close();
            RemoteControlTabView.Relay = oldRelay;
            MainShellWindow.RemoteJoinAttention = oldAttention;
            global::ConditioningControlPanel.Avalonia.Platform.OsNotifications.Sink = oldSink;
        }
    });
}
